using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace MacroTeclas
{
    internal static class IntegrationTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
        private static IntPtr editorWindow;
        private static IntPtr targetWindow;

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 2 && (args[0] == "--editor" || args[0] == "--receiver" || args[0] == "--mouse-receiver"))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (args[0] == "--editor") Application.Run(new MacroForm(new MacroStore(args[1])));
                else if (args[0] == "--mouse-receiver") RunMouseReceiver(args[1]);
                else RunReceiver(args[1]);
                return 0;
            }

            try
            {
                if (args[0] == "--notepad") TestNotepad(args[1]);
                else if (args[0] == "--side-buttons") TestSideButtons(args[1]);
                else if (args[0] == "--mouse-actions") TestMouseActions(args[1]);
                else RunScenario(args[0]);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void TestMouseActions(string folder)
        {
            Until(DesktopIsIdle, "The desktop was busy. Live keyboard and mouse input was skipped.");
            Directory.CreateDirectory(folder);
            string macrosFile = Path.Combine(folder, "macros.json");
            string eventFile = Path.Combine(folder, "keys.log");

            // An older running MacroTeclas does not recognize the mouse playback marker.
            bool testSideButtons = !Process.GetProcesses().Any(process => process.ProcessName.StartsWith("MacroTeclas", StringComparison.OrdinalIgnoreCase));
            var macro = new MacroDefinition
            {
                Id = Guid.NewGuid(), Name = "Teclas e cliques",
                Shortcut = testSideButtons ? new KeyStroke { MouseButton = MouseButtonId.Side1 } : Stroke(Keys.F20),
                Steps = new List<MacroStep>()
            };
            var expected = new List<string>();
            foreach (int button in new[] { MouseButtonId.Left, MouseButtonId.Right, MouseButtonId.Middle })
            {
                macro.Steps.Add(new MacroStep { Key = new KeyStroke { MouseButton = button }, DelayMs = 80 });
            }
            macro.Steps.Insert(1, new MacroStep { Key = Stroke(Keys.A), DelayMs = 80 });
            expected.AddRange(new[] { "Left down", "Left up", "A", "Right down", "Right up", "Middle down", "Middle up" });
            if (testSideButtons)
            {
                macro.Steps.Add(new MacroStep { Key = new KeyStroke { MouseButton = MouseButtonId.Side1 }, DelayMs = 80 });
                macro.Steps.Add(new MacroStep { Key = new KeyStroke { MouseButton = MouseButtonId.Side2 }, DelayMs = 80 });
                expected.AddRange(new[] { "XButton1 down", "XButton1 up", "XButton2 down", "XButton2 up" });
            }
            new MacroStore(macrosFile).Save(new List<MacroDefinition> { macro });

            IntPtr previousWindow = GetForegroundWindow();
            Point previousCursor;
            GetCursorPos(out previousCursor);
            using (var target = StartChild("--mouse-receiver", eventFile))
            using (var editor = StartChild("--editor", macrosFile))
            {
                try
                {
                    targetWindow = FindWindow(target);
                    editorWindow = FindWindow(editor);
                    FocusTarget();
                    Rectangle rect;
                    GetWindowRect(targetWindow, out rect);
                    var testPoint = new Point(rect.Left + 100, rect.Top + 100);
                    Assert(GetAncestor(WindowFromPoint(testPoint), 2) == targetWindow, "Mouse playback is confined to the test target");
                    SetCursorPos(testPoint.X, testPoint.Y);
                    if (testSideButtons) ClickSideButton(targetWindow, MouseButtonId.Side1);
                    else Tap(targetWindow, Keys.F20);
                    Until(() => ReadKeys(eventFile).Count >= expected.Count, "The receiver gets both mouse button edges and the keyboard step");
                    var received = ReadKeys(eventFile);
                    Assert(received.Select(line => line[0]).SequenceEqual(expected), "Mouse and keyboard events arrive in order without retriggering the macro");
                    Assert(MillisecondsBetween(received[1], received[2]) >= 70, "The click respects its configured delay before the keyboard step");
                    Point afterPlayback;
                    GetCursorPos(out afterPlayback);
                    Assert(afterPlayback == testPoint, "Clicks use the current pointer location");
                }
                finally
                {
                    Close(editor);
                    Close(target);
                    SetCursorPos(previousCursor.X, previousCursor.Y);
                    if (previousWindow != IntPtr.Zero) SetForegroundWindow(previousWindow);
                }
            }
            Console.WriteLine(testSideButtons ? "PASS: all five mouse buttons and the keyboard step were delivered without retriggering."
                : "PASS: left, right, middle and keyboard input reached the test window. Side-button injection was skipped because another MacroTeclas is running.");
        }

        private static void RunMouseReceiver(string path)
        {
            using (var window = new Form { Text = "MacroTeclas — teste de cliques", StartPosition = FormStartPosition.CenterScreen, Size = new Size(530, 275), KeyPreview = true })
            {
                var button = new Button { Dock = DockStyle.Fill, Text = "Janela de teste" };
                Action<string> record = value => File.AppendAllText(path, value + "," + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
                window.KeyDown += (_, args) => record(args.KeyCode.ToString());
                button.MouseDown += (_, args) => record(args.Button + " down");
                button.MouseUp += (_, args) => record(args.Button + " up");
                window.Controls.Add(button);
                Application.Run(window);
            }
        }

        private static void TestSideButtons(string folder)
        {
            Until(DesktopIsIdle, "The desktop was busy. Live keyboard and mouse input was skipped.");
            Directory.CreateDirectory(folder);
            string macrosFile = Path.Combine(folder, "macros.json");
            string keysFile = Path.Combine(folder, "keys.log");
            var store = new MacroStore(macrosFile);
            var macro = new MacroDefinition
            {
                Id = Guid.NewGuid(), Name = "Disparo inicial", Shortcut = Stroke(Keys.F15),
                Steps = new List<MacroStep> { new MacroStep { Key = Stroke(Keys.D1), EveryMs = 8000 } }
            };
            foreach (Keys key in new[] { Keys.D2, Keys.D3, Keys.D4, Keys.D6 }) macro.Steps.Add(new MacroStep { Key = Stroke(key), DelayMs = 10 });
            store.Save(new List<MacroDefinition> { macro });

            IntPtr previous = GetForegroundWindow();
            using (var receiver = StartChild("--receiver", keysFile))
            using (var editor = StartChild("--editor", macrosFile))
            {
                try
                {
                    editorWindow = FindWindow(editor);
                    targetWindow = FindWindow(receiver);
                    for (int button = 1; button <= 2; button++)
                    {
                        Focus(editorWindow);
                        Button("Associar tecla");
                        Until(() => Find("Cancelar captura", AutomationElement.NameProperty) != null, "Side-button capture armed");
                        ClickSideButton(editorWindow, button);
                        Until(() => Find("Mouse " + (button + 3), AutomationElement.NameProperty) != null, "Editor recognized the side button");
                        Button("Salvar");
                        Until(() => store.Load().Single().Shortcut.MouseButton == button, "The side button was saved");

                        FocusTarget();
                        int previousCount = ReadKeys(keysFile).Count;
                        int previousReleases = ReadKeys(keysFile + ".up").Count;
                        var elapsed = Stopwatch.StartNew();
                        ClickSideButton(targetWindow, button);
                        Until(() => ReadKeys(keysFile).Count > previousCount, "Side button globally triggered the macro");
                        Assert(elapsed.ElapsedMilliseconds < 400, "The key 1 arrived immediately with an 8000 ms interval configured");
                        Until(() => ReadKeys(keysFile).Count >= previousCount + 5, "The other four keys followed");
                        var received = ReadKeys(keysFile).Skip(previousCount).Take(5).ToArray();
                        Assert(received.Select(tap => tap[0]).SequenceEqual(new[] { "D1", "D2", "D3", "D4", "D6" }), "Windows delivered the first press and the exact sequence");
                        var firstRelease = ReadKeys(keysFile + ".up").Skip(previousReleases).First();
                        Assert(firstRelease[0] == "D1" && MillisecondsBetween(received[0], firstRelease) >= 24
                            && MillisecondsBetween(firstRelease, received[1]) >= 0, "The target observes key 1 held and released before key 2");
                        Assert(!File.Exists(keysFile + ".mouse"), "The bound button was consumed so it would not also navigate in the receiver");
                        ClickSideButton(targetWindow, button);
                        ClickSideButton(targetWindow, button);
                        Until(() => ReadKeys(keysFile).Count > previousCount + 5, "Resuming with the side button sends key 1 immediately");
                        var restarted = ReadKeys(keysFile).Skip(previousCount + 5).ToArray();
                        Assert(restarted.Length == 1 && restarted[0][0] == "D1", "Resuming restarts the period without replaying the completed sequence");
                        ClickSideButton(targetWindow, button);
                    }
                    Focus(editorWindow);
                    Button("Desativar macro");
                    Until(() => store.Load().Single().Disabled, "The macro stays disabled when reopened");
                    FocusTarget();
                    int disabledCount = ReadKeys(keysFile).Count;
                    ClickSideButton(targetWindow, 2);
                    Until(() => File.Exists(keysFile + ".mouse"), "The old shortcut passed through as a normal mouse button while disabled");
                    Assert(ReadKeys(keysFile).Count == disabledCount, "A disabled shortcut sends no macro keys");
                    Focus(editorWindow);
                    Button("Habilitar macro");
                    Until(() => !store.Load().Single().Disabled, "Enabling restores the saved shortcut");
                    FocusTarget();
                    ClickSideButton(targetWindow, 2);
                    Until(() => ReadKeys(keysFile).Count > disabledCount, "The restored shortcut triggers the macro");
                    ClickSideButton(targetWindow, 2);
                    Console.WriteLine("PASS: both side buttons work, key 1 arrives first, and the shortcut passes through while the macro is disabled.");
                }
                finally
                {
                    Close(editor);
                    Close(receiver);
                    if (previous != IntPtr.Zero) SetForegroundWindow(previous);
                }
            }
        }

        private static void TestNotepad(string folder)
        {
            Directory.CreateDirectory(folder);
            string macrosFile = Path.Combine(folder, "macros.json");
            var sequence = new MacroDefinition
            {
                Id = Guid.NewGuid(), Name = "Notepad ABC", Shortcut = Stroke(Keys.F8), Repeat = false,
                Steps = new List<MacroStep>
                {
                    new MacroStep { Key = Stroke(Keys.A), DelayMs = 140 },
                    new MacroStep { Key = Stroke(Keys.B), DelayMs = 220 },
                    new MacroStep { Key = Stroke(Keys.C), DelayMs = 0 }
                }
            };
            new MacroStore(macrosFile).Save(new List<MacroDefinition> { sequence });
            string name = "MacroTeclas-teste-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string path = Path.Combine(folder, name + ".txt");
            File.WriteAllText(path, "");

            Until(DesktopIsIdle, "The desktop was busy. Notepad keyboard input was skipped.");
            IntPtr previous = GetForegroundWindow();
            using (var editor = StartChild("--editor", macrosFile))
            using (Process.Start("notepad.exe", "\"" + path + "\""))
            {
                try
                {
                    FindWindow(editor);
                    IntPtr notepad = IntPtr.Zero;
                    Until(() => (notepad = NotepadWindow(name)) != IntPtr.Zero, "Notepad opened the isolated test file");
                    Focus(notepad);
                    Tap(notepad, Keys.F8);
                    Thread.Sleep(650);
                    Assert(NotepadWindow(name) == notepad && GetForegroundWindow() == notepad, "Still in the Notepad test file");
                    SendKey(notepad, Keys.ControlKey, false);
                    try { Tap(notepad, Keys.S); }
                    finally { keybd_event((byte)Keys.ControlKey, (byte)MapVirtualKey((uint)Keys.ControlKey, 0), 2, UIntPtr.Zero); }
                    Until(() => File.ReadAllText(path) == "abc", "Notepad received and saved exactly abc");
                    Assert(NotepadWindow(name) == notepad && GetForegroundWindow() == notepad, "Close only the Notepad test file");
                    SendKey(notepad, Keys.ControlKey, false);
                    try { Tap(notepad, Keys.W); }
                    finally { keybd_event((byte)Keys.ControlKey, (byte)MapVirtualKey((uint)Keys.ControlKey, 0), 2, UIntPtr.Zero); }
                    Console.WriteLine("PASS: the three-key macro produced exactly abc in Windows Notepad.");
                }
                finally
                {
                    Close(editor);
                    if (previous != IntPtr.Zero) SetForegroundWindow(previous);
                }
            }
        }

        private static KeyStroke Stroke(Keys key)
        {
            return new KeyStroke { VirtualKey = (int)key, ScanCode = (int)MapVirtualKey((uint)key, 0) };
        }

        private static IntPtr NotepadWindow(string name)
        {
            IntPtr handle = IntPtr.Zero;
            foreach (var process in Process.GetProcessesByName("Notepad"))
            {
                using (process)
                {
                    if (process.MainWindowTitle.Contains(name)) handle = process.MainWindowHandle;
                }
            }
            return handle;
        }

        private static void RunScenario(string folder)
        {
            Until(DesktopIsIdle, "The desktop was busy. Test keyboard input was skipped.");
            Directory.CreateDirectory(folder);
            string macrosFile = Path.Combine(folder, "macros.json");
            string eventFile = Path.Combine(folder, "keys.log");
            IntPtr previousWindow = GetForegroundWindow();

            using (var target = StartChild("--receiver", eventFile))
            {
                targetWindow = FindWindow(target);
                try
                {
                    using (var editor = StartChild("--editor", macrosFile))
                    {
                        editorWindow = FindWindow(editor);
                        try { CreateAndTest(macrosFile, eventFile, folder); }
                        catch
                        {
                            SaveWindowImage(editorWindow, Path.Combine(folder, "failed.png"));
                            var controls = AutomationElement.FromHandle(editorWindow).FindAll(TreeScope.Descendants, Condition.TrueCondition);
                            Console.Error.WriteLine(string.Join(" | ", controls.Cast<AutomationElement>().Select(element => element.Current.Name)));
                            throw;
                        }
                        finally { Close(editor); }
                    }

                    using (var editor = StartChild("--editor", macrosFile))
                    {
                        editorWindow = FindWindow(editor);
                        try
                        {
                            Focus(editorWindow);
                            Button("Nova macro");
                            Assert(Find("MacroName", AutomationElement.AutomationIdProperty) != null, "Macro editor after reopen");
                            FocusTarget();
                            int previous = ReadKeys(eventFile).Count;
                            Tap(targetWindow, Keys.F8);
                            Until(() => ReadKeys(eventFile).Count >= previous + 3, "Playback after reopening app");
                            Assert(ReadKeys(eventFile).Skip(previous).Take(3).Select(line => line[0]).SequenceEqual(new[] { "A", "B", "C" }), "Saved sequence after reopen");
                        }
                        finally { Close(editor); }
                    }

                    Console.WriteLine("PASS: opening, capture, saving, configuration validation, reorder, repeat, pause/resume, global hotkeys, same-key playback, editor focus, and reopen.");
                }
                finally
                {
                    Close(target);
                    if (previousWindow != IntPtr.Zero) SetForegroundWindow(previousWindow);
                }
            }
        }

        private static void CreateAndTest(string macrosFile, string eventFile, string folder)
        {
            Focus(editorWindow);
            SetName("Sequência ABC");
            Capture("Adicionar tecla", Keys.A);
            Capture("Adicionar tecla", Keys.C);
            Capture("Adicionar tecla", Keys.B);
            Button("Subir");
            SetDelay(0, "180");
            SetDelay(1, "420");
            SetDelay(2, "0");
            Capture("Associar tecla", Keys.F8);
            Button("Salvar");

            var store = new MacroStore(macrosFile);
            Until(() => File.Exists(macrosFile), "First macro saved");
            var once = store.Load().Single();
            Assert(once.Name == "Sequência ABC" && !once.Repeat && once.Shortcut.VirtualKey == (int)Keys.F8, "Name, mode and shortcut persisted");
            Assert(once.Steps.Select(step => step.Key.VirtualKey).SequenceEqual(new[] { 65, 66, 67 }), "Reordered sequence saved");
            Assert(once.Steps.Select(step => step.DelayMs).SequenceEqual(new[] { 180, 420, 0 }), "Editable delays persisted");

            Button("Nova macro");
            SetName("Repetir D");
            Capture("Adicionar tecla", Keys.D);
            Capture("Adicionar tecla", Keys.F9);
            SetDelay(0, "330");
            SetDelay(1, "200");
            Capture("Associar tecla", Keys.F8);
            Until(() => Find("F8 já está associada a outra macro.", AutomationElement.NameProperty) != null, "Duplicate shortcut feedback");
            Capture("Associar tecla", Keys.F9);
            var repeat = Find("Repetir sequência", AutomationElement.NameProperty);
            ((TogglePattern)repeat.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            Button("Salvar");
            Until(() => store.Load().Count == 2, "Second macro saved");
            Assert(store.Load()[1].Repeat, "Repeat option saved");
            SaveWindowImage(editorWindow, Path.Combine(folder, "editor.png"));

            FocusTarget();
            Tap(targetWindow, Keys.F8);
            Until(() => ReadKeys(eventFile).Count >= 1, "First step sent to focused window");
            Thread.Sleep(55);
            Tap(targetWindow, Keys.F8);
            Thread.Sleep(230);
            Assert(ReadKeys(eventFile).Count == 1 && ReadKeys(eventFile)[0][0] == "A", "Paused without sending later steps");
            Stopwatch resumed = Stopwatch.StartNew();
            Tap(targetWindow, Keys.F8);
            Until(() => ReadKeys(eventFile).Count >= 2, "Second step after resuming");
            Assert(resumed.ElapsedMilliseconds >= 55, "Resumed with the remaining wait");
            Until(() => ReadKeys(eventFile).Count >= 3, "Third step");
            Thread.Sleep(220);
            var onceEvents = ReadKeys(eventFile);
            Assert(onceEvents.Select(line => line[0]).SequenceEqual(new[] { "A", "B", "C" }), "Correct order and exactly one pass");
            Assert(MillisecondsBetween(onceEvents[1], onceEvents[2]) >= 400, "The second interval respected its configured duration");

            SendKey(targetWindow, Keys.F9, false);
            Until(() => ReadKeys(eventFile).Count >= 4, "First step of repeating macro");
            SendKey(targetWindow, Keys.F9, false);
            SendKey(targetWindow, Keys.F9, false);
            SendKey(targetWindow, Keys.F9, true);
            Until(() => ReadKeys(eventFile).Count >= 6, "Held trigger does not retrigger and macro can type its own trigger");
            var repeated = ReadKeys(eventFile).Skip(3).Take(3).ToList();
            Assert(repeated.Select(line => line[0]).SequenceEqual(new[] { "D", "F9", "D" }), "Repeated sequence with playback marker");
            Assert(MillisecondsBetween(repeated[0], repeated[1]) >= 310 && MillisecondsBetween(repeated[1], repeated[2]) >= 185,
                "Repeating macro respects both delays, including wraparound");

            Tap(targetWindow, Keys.F8);
            Until(() => ReadKeys(eventFile).Skip(6).Any(line => line[0] == "C"), "The second macro completes while another is running");
            var concurrent = ReadKeys(eventFile).Skip(6).Select(line => line[0]).ToArray();
            Assert(concurrent.Where(key => key == "A" || key == "B" || key == "C").SequenceEqual(new[] { "A", "B", "C" }), "The one-shot macro keeps its own order");
            Assert(concurrent.Contains("F9") || concurrent.Contains("D"), "Starting one macro does not pause the repeating macro");

            Tap(targetWindow, Keys.F9);
            int pausedCount = ReadKeys(eventFile).Count;
            Thread.Sleep(400);
            Assert(ReadKeys(eventFile).Count == pausedCount, "The repeating macro pauses with its own shortcut");
            Tap(targetWindow, Keys.F9);
            Until(() => ReadKeys(eventFile).Count > pausedCount, "The repeating macro resumes with its own shortcut");
            Focus(editorWindow);
            int entered = ReadKeys(eventFile).Count;
            Thread.Sleep(300);
            Assert(ReadKeys(eventFile).Count == entered, "Focusing editor pauses playback");
        }

        private static void SetName(string value)
        {
            var element = Find("MacroName", AutomationElement.AutomationIdProperty);
            ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        }

        private static void SetDelay(int row, string value)
        {
            var cell = Find("Espera após (ms) Linha " + row, AutomationElement.NameProperty);
            var cellBounds = cell.Current.BoundingRectangle;
            Assert(!cellBounds.IsEmpty, "Delay cell is visible");
            int x = (int)(cellBounds.Left + cellBounds.Width / 2);
            int y = (int)(cellBounds.Top + cellBounds.Height / 2);
            Click(editorWindow, x, y);
            Tap(editorWindow, Keys.F2);
            SendKey(editorWindow, Keys.ControlKey, false);
            Tap(editorWindow, Keys.A);
            SendKey(editorWindow, Keys.ControlKey, true);
            foreach (char digit in value) Tap(editorWindow, (Keys)digit);
            Tap(editorWindow, Keys.Enter);
        }

        private static AutomationElement Find(string text, AutomationProperty property)
        {
            return AutomationElement.FromHandle(editorWindow).FindFirst(TreeScope.Descendants, new PropertyCondition(property, text));
        }

        private static void Button(string name)
        {
            AutomationElement item = null;
            Until(() => (item = Find(name, AutomationElement.NameProperty)) != null && item.Current.IsEnabled, "Enabled button " + name);
            ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Thread.Sleep(60);
        }

        private static void Capture(string button, Keys key)
        {
            Console.WriteLine("Capture " + key + " with " + button);
            Button(button);
            Until(() => Find("Cancelar captura", AutomationElement.NameProperty) != null, "Capture started");
            Tap(editorWindow, key);
            Until(() => Find(button, AutomationElement.NameProperty) != null, "Key was captured");
        }

        private static void Tap(IntPtr window, Keys key)
        {
            SendKey(window, key, false);
            SendKey(window, key, true);
            Thread.Sleep(25);
        }

        private static void SendKey(IntPtr window, Keys key, bool up)
        {
            Assert(GetForegroundWindow() == window, "Foreground verified before test key " + key);
            keybd_event((byte)key, (byte)MapVirtualKey((uint)key, 0), up ? 2u : 0u, UIntPtr.Zero);
        }

        private static void RunReceiver(string path)
        {
            using (var window = new Form { Text = "MacroTeclas — teste de teclado", StartPosition = FormStartPosition.CenterScreen, Size = new Size(530, 275) })
            {
                var text = new TextBox { Dock = DockStyle.Fill, Multiline = true };
                text.KeyDown += delegate(object sender, KeyEventArgs args)
                {
                    File.AppendAllText(path, args.KeyCode + "," + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
                };
                text.KeyUp += delegate(object sender, KeyEventArgs args)
                {
                    File.AppendAllText(path + ".up", args.KeyCode + "," + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
                };
                text.MouseDown += delegate(object sender, MouseEventArgs args)
                {
                    if (args.Button == MouseButtons.XButton1 || args.Button == MouseButtons.XButton2) File.AppendAllText(path + ".mouse", args.Button + Environment.NewLine);
                };
                window.Controls.Add(text);
                Application.Run(window);
            }
        }

        private static Process StartChild(string mode, string path)
        {
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath, mode + " \"" + path + "\"") { UseShellExecute = false, CreateNoWindow = true });
        }

        private static IntPtr FindWindow(Process process)
        {
            Until(() => { process.Refresh(); return process.MainWindowHandle != IntPtr.Zero; }, "Test window opened");
            return process.MainWindowHandle;
        }

        private static void Close(Process process)
        {
            if (process.HasExited) return;
            process.CloseMainWindow();
            if (process.WaitForExit(1200)) return;
            process.Kill();
            process.WaitForExit();
        }

        private static List<string[]> ReadKeys(string file)
        {
            if (!File.Exists(file)) return new List<string[]>();
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
            {
                return reader.ReadToEnd().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split(',')).Where(parts => parts.Length == 2 && parts[1].Length >= 18).ToList();
            }
        }

        private static double MillisecondsBetween(string[] first, string[] second)
        {
            return TimeSpan.FromTicks(long.Parse(second[1], CultureInfo.InvariantCulture) - long.Parse(first[1], CultureInfo.InvariantCulture)).TotalMilliseconds;
        }

        private static void FocusTarget() { Focus(targetWindow); }

        private static void Focus(IntPtr window)
        {
            if (GetForegroundWindow() != window)
            {
                ShowWindow(window, 9);
                SetForegroundWindow(window);
                Thread.Sleep(140);
            }
            if (GetForegroundWindow() != window)
            {
                const uint NoMoveResizeOrActivate = 0x0013;
                SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, NoMoveResizeOrActivate);
                try
                {
                    Rectangle rect;
                    if (GetWindowRect(window, out rect))
                    {
                        int x = rect.Left + 70;
                        int y = rect.Top + 15;
                        if (GetAncestor(WindowFromPoint(new Point(x, y)), 2) == window) ClickAt(x, y);
                    }
                }
                finally { SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, NoMoveResizeOrActivate); }
            }
            Until(() => GetForegroundWindow() == window, "Focused the expected test window " + window + " (foreground was " + GetForegroundWindow() + ")");
        }

        private static void Click(IntPtr window, int x, int y)
        {
            Assert(GetForegroundWindow() == window && GetAncestor(WindowFromPoint(new Point(x, y)), 2) == window, "Test click is within the intended window");
            ClickAt(x, y);
        }

        private static void ClickSideButton(IntPtr window, int button)
        {
            Rectangle rect;
            GetWindowRect(window, out rect);
            int x = rect.Left + 100;
            int y = rect.Top + 100;
            Assert(GetForegroundWindow() == window && GetAncestor(WindowFromPoint(new Point(x, y)), 2) == window, "The side button is sent only in the intended window");
            Point cursor;
            GetCursorPos(out cursor);
            try
            {
                SetCursorPos(x, y);
                mouse_event(0x0080, 0, 0, (uint)button, UIntPtr.Zero);
                mouse_event(0x0100, 0, 0, (uint)button, UIntPtr.Zero);
            }
            finally { SetCursorPos(cursor.X, cursor.Y); }
            Thread.Sleep(30);
        }

        private static void ClickAt(int x, int y)
        {
            Point cursor;
            GetCursorPos(out cursor);
            SetCursorPos(x, y);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(85);
            SetCursorPos(cursor.X, cursor.Y);
        }

        private static void SaveWindowImage(IntPtr handle, string path)
        {
            Rectangle rect;
            GetWindowRect(handle, out rect);
            using (var image = new Bitmap(rect.Width - rect.Left, rect.Height - rect.Top))
            using (var graphic = Graphics.FromImage(image))
            {
                IntPtr deviceContext = graphic.GetHdc();
                try { PrintWindow(handle, deviceContext, 2); }
                finally { graphic.ReleaseHdc(deviceContext); }
                image.Save(path, ImageFormat.Png);
            }
        }

        private static void Until(Func<bool> check, string message)
        {
            var elapsed = Stopwatch.StartNew();
            while (!check())
            {
                Assert(elapsed.Elapsed < Timeout, message);
                Thread.Sleep(15);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static bool DesktopIsIdle()
        {
            var info = new LastInputInfo { Size = 8 };
            return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.LastInput) > 4000;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint Size, LastInput;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr info);
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint key, uint mode);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flag);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rectangle rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);
    }
}
