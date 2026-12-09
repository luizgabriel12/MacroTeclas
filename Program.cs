using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MacroTeclas
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool first;
            using (var instance = new Mutex(true, @"Local\MacroTeclas", out first))
            {
                if (!first)
                {
                    MessageBox.Show("O MacroTeclas já está aberto.", "MacroTeclas", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                try
                {
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacroTeclas");
                    var store = new MacroStore(Path.Combine(folder, "macros-v9.json"),
                        Path.Combine(folder, "macros-v8.json"), Path.Combine(folder, "macros-v7.json"), Path.Combine(folder, "macros-v6.json"),
                        Path.Combine(folder, "macros-v3.json"), Path.Combine(folder, "macros-v2.json"), Path.Combine(folder, "macros.json"));
                    Application.Run(new MacroForm(store));
                }
                finally
                {
                    instance.ReleaseMutex();
                }
            }
        }
    }
}
