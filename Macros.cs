using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace MacroTeclas
{
    internal static class MouseButtonId
    {
        public const int Side1 = 1;
        public const int Side2 = 2;
        public const int Left = 3;
        public const int Right = 4;
        public const int Middle = 5;
    }

    [DataContract]
    internal sealed class KeyStroke
    {
        [DataMember] public int VirtualKey;
        [DataMember] public int ScanCode;
        [DataMember] public bool Extended;
        [DataMember(EmitDefaultValue = false)] public int MouseButton;

        public int Identity
        {
            get { return MouseButton == 0 ? VirtualKey | (ScanCode << 8) | (Extended ? 1 << 24 : 0) : (1 << 25) | MouseButton; }
        }

        public bool CanSend
        {
            get
            {
                if (MouseButton != 0)
                {
                    return MouseButton >= MouseButtonId.Side1 && MouseButton <= MouseButtonId.Middle
                        && VirtualKey == 0 && ScanCode == 0 && !Extended;
                }
                return VirtualKey >= 8 && VirtualKey <= 254 && VirtualKey != 0xE5 && VirtualKey != 0xE7 && ScanCode >= 0 && ScanCode <= 0xFF;
            }
        }

        public bool CanBind
        {
            get
            {
                if (!CanSend) return false;
                if (MouseButton != 0) return MouseButton == MouseButtonId.Side1 || MouseButton == MouseButtonId.Side2;
                return (VirtualKey < 0x10 || VirtualKey > 0x12)
                    && VirtualKey != 0x5B && VirtualKey != 0x5C
                    && (VirtualKey < 0xA0 || VirtualKey > 0xA5);
            }
        }
    }

    [DataContract]
    internal sealed class MacroStep
    {
        [DataMember] public KeyStroke Key;
        [DataMember] public int DelayMs;
        [DataMember(EmitDefaultValue = false)] public int EveryMs;
        [DataMember(EmitDefaultValue = false)] public int PauseAfterReleaseMs;
        [DataMember(EmitDefaultValue = false)] public int BurstEveryMs;
    }

    [DataContract]
    internal sealed class MacroDefinition
    {
        [DataMember] public Guid Id;
        [DataMember] public string Name;
        [DataMember(EmitDefaultValue = false)] public KeyStroke Shortcut;
        [DataMember] public bool Repeat;
        [DataMember(EmitDefaultValue = false)] public bool Disabled;
        [DataMember] public List<MacroStep> Steps;
    }

    internal sealed class MacroStore
    {
        private readonly string path;
        private readonly string[] legacyPaths;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<MacroDefinition>));
        private bool preserveUnreadableFile;

        public MacroStore(string path, params string[] legacyPaths)
        {
            this.path = path;
            this.legacyPaths = legacyPaths;
        }

        public List<MacroDefinition> Load()
        {
            string source = File.Exists(path) ? path : Array.Find(legacyPaths, File.Exists);
            if (source == null) return new List<MacroDefinition>();

            try
            {
                using (var file = File.OpenRead(source))
                {
                    var macros = (List<MacroDefinition>)serializer.ReadObject(file);
                    Validate(macros);
                    return macros;
                }
            }
            catch (SerializationException)
            {
                preserveUnreadableFile = source == path;
                throw;
            }
        }

        public void Save(List<MacroDefinition> macros)
        {
            Validate(macros);
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            string temporary = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    serializer.WriteObject(file, macros);
                    file.Flush(true);
                }

                if (File.Exists(path))
                {
                    string backup = preserveUnreadableFile ? path + "." + DateTime.UtcNow.Ticks + ".bak" : null;
                    File.Replace(temporary, path, backup);
                }
                else
                {
                    File.Move(temporary, path);
                }

                preserveUnreadableFile = false;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Validate(List<MacroDefinition> macros)
        {
            if (macros == null) throw new SerializationException("Lista de macros inválida.");

            var ids = new HashSet<Guid>();
            var shortcuts = new HashSet<int>();
            foreach (var macro in macros)
            {
                if (macro == null || macro.Id == Guid.Empty || !ids.Add(macro.Id)
                    || string.IsNullOrWhiteSpace(macro.Name)
                    || (macro.Shortcut != null && (!macro.Shortcut.CanBind || !shortcuts.Add(macro.Shortcut.Identity)))
                    || macro.Steps == null || macro.Steps.Count == 0)
                {
                    throw new SerializationException("Macro inválida.");
                }

                foreach (var step in macro.Steps)
                {
                    if (step == null || step.Key == null || !step.Key.CanSend || step.DelayMs < 0 || step.EveryMs < 0 || step.PauseAfterReleaseMs < 0)
                    {
                        throw new SerializationException("Tecla ou intervalo inválido.");
                    }
                    if (step.BurstEveryMs < 0 || (step.BurstEveryMs > 0 && (step.EveryMs == 0 || step.BurstEveryMs >= step.PauseAfterReleaseMs)))
                    {
                        throw new SerializationException("Intervalo de toque inválido.");
                    }
                }
            }
        }
    }
}
