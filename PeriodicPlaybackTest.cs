using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace MacroTeclas
{
    internal static class PeriodicPlaybackTest
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                TestSaveAndReassignShortcut(args[0]);
                TestMouseActions(args[0]);
                TestIndependentMacros();
                TestMacrosSharingAButton();
                TestStorageAndEditor(args[0]);
                TestOverlappingCadences();
                TestRepeatedTapsDuringWait();
                TestPauseLongerThanPeriod();
                TestFastPeriodicDoesNotStarveSequence();
                TestSinglePassWithIndependentKeys();
                TestPauseReleasesFirstKey();
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void TestIndependentMacros()
        {
            var first = Macro(Step(Keys.D1, 450, true, 130), Step(Keys.D2, 16));
            var second = Macro(Step(Keys.A, 11), Step(Keys.B, 11));
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(first);
                harness.Playback.Toggle(second);
                Assert(harness.Playback.State(first.Id) == "Em execução" && harness.Playback.State(second.Id) == "Em execução",
                    "Starting another macro keeps the first running");
                Assert(harness.Events.Take(2).Select(tap => tap.Key).SequenceEqual(new[] { Keys.D1, Keys.A }),
                    "The wait in the first macro does not delay different keys in the second");
                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.D2) >= 3, 1500);

                harness.Playback.Toggle(first);
                int pausedAt = harness.Events.Count;
                harness.RunFor(100);
                var whilePaused = harness.Events.Skip(pausedAt).ToArray();
                Assert(harness.Playback.State(first.Id) == "Pausada" && harness.Playback.State(second.Id) == "Em execução",
                    "Pausing by shortcut changes only that macro's state");
                Assert(whilePaused.Length >= 3 && whilePaused.All(tap => tap.Key == Keys.A || tap.Key == Keys.B), "The other macro continues by itself");

                int resumeAt = harness.Events.Count;
                harness.Playback.Toggle(first);
                Assert(harness.Events[resumeAt].Key == Keys.D1, "Resuming restarts the first macro's periodic key");
                harness.Playback.Reset(second.Id);
                int removedAt = harness.Events.Count;
                harness.Until(() => harness.Events.Count > removedAt, 1500);
                Assert(harness.Playback.State(first.Id) == "Em execução" && harness.Playback.State(second.Id) == "Pronta"
                    && harness.Events[removedAt].Key == Keys.D2, "Resetting one macro leaves the other running");
            }
            Console.WriteLine("PASS: two macros run together and starting, pausing, resuming or resetting one leaves the other running.");
        }

        private static void TestMacrosSharingAButton()
        {
            var button = new KeyStroke { MouseButton = MouseButtonId.Left };
            var first = Macro(new MacroStep { Key = button, EveryMs = 1 });
            var second = Macro(new MacroStep { Key = button, DelayMs = 0 }, Step(Keys.A, 0));
            second.Repeat = false;
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(first);
                harness.Playback.Toggle(second);
                Assert(harness.Events.Count == 1 && harness.Releases.Count == 0, "A second macro waits for a shared button that is still held");
                harness.Until(() => harness.Playback.State(second.Id) == "Pronta", 1500);
                Assert(harness.Events.Count >= 3 && harness.Releases[0].Milliseconds <= harness.Events[1].Milliseconds
                    && harness.Events[1].MouseButton == MouseButtonId.Left && harness.Events[2].Key == Keys.A, "The second macro plays the shared click after the release");
                Assert(harness.Playback.State(first.Id) == "Em execução", "A one-shot macro ending does not stop another macro");
            }
            Console.WriteLine("PASS: a shared button is released before another macro uses it, and one-shot completion is independent.");
        }

        private static void TestSaveAndReassignShortcut(string folder)
        {
            string path = Path.Combine(folder, "editor", "macros.json");
            var store = new MacroStore(path);
            var mouse = new KeyStroke { MouseButton = 1 };
            using (var form = new MacroForm(store))
            {
                var name = (TextBox)form.Controls.Find("MacroName", true).Single();
                var grid = (DataGridView)form.Controls.Find("MacroSteps", true).Single();
                Invoke(form, "NewMacro");
                name.Text = "Primeira macro";
                CaptureInEditor(form, new KeyStroke { VirtualKey = (int)Keys.D1 }, false);
                Assert((bool)Invoke(form, "SaveEditor"), "A new macro with a name and a key can be saved before binding its shortcut");
                Assert(store.Load().Single().Shortcut == null && store.Load().Single().Steps.Count == 1, "The new row reaches persistent storage");

                grid.CurrentCell = grid.Rows[0].Cells[1];
                Assert(grid.BeginEdit(true), "Start typing in the interval cell");
                ((TextBox)grid.EditingControl).Text = "215";
                var status = (Label)form.Controls.Find("MacroStatus", true).Single();
                Assert(status.Text.StartsWith("Alterações pendentes"), "Typing clears the previous save confirmation");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert(!(bool)Invoke(form, "SaveEditor"), "A failed write does not confirm the save");
                    Assert(status.Text.StartsWith("Não foi possível salvar") && store.Load().Single().Steps[0].DelayMs == 100,
                        "A failed write keeps the previous saved value and shows an error");
                }
                Assert((bool)Invoke(form, "SaveEditor"), "Retry saves the edit without pressing Enter in the grid");
                Assert(store.Load().Single().Steps[0].DelayMs == 215, "The edit persists without pressing Enter first");

                CaptureInEditor(form, mouse, true);
                Assert((bool)Invoke(form, "SaveEditor"), "Bind a side button to the first macro");
                grid.Rows[0].Cells[1].Value = "325";
                Invoke(form, "RemoveShortcut");
                var unbound = store.Load().Single();
                Assert(unbound.Shortcut == null && unbound.Steps[0].DelayMs == 215, "Removing the shortcut saves that change without saving in-progress edits");
                Assert((string)grid.Rows[0].Cells[1].Value == "325", "Removing the shortcut preserves the current draft");
                Assert((bool)Invoke(form, "SaveEditor"), "Save remaining edits on the unbound macro");

                Invoke(form, "NewMacro");
                name.Text = "Segunda macro";
                CaptureInEditor(form, new KeyStroke { VirtualKey = (int)Keys.D2 }, false);
                CaptureInEditor(form, mouse, true);
                Assert((bool)Invoke(form, "SaveEditor"), "The new macro can take over the removed shortcut");
            }

            var reopened = new MacroStore(path).Load();
            Assert(reopened.Count == 2 && reopened[0].Shortcut == null && reopened[0].Steps[0].DelayMs == 325,
                "The edited first macro stays saved and unbound after reopening");
            Assert(reopened[1].Shortcut.MouseButton == 1 && reopened[1].Steps[0].Key.VirtualKey == (int)Keys.D2,
                "The second macro owns the reassigned shortcut after reopening");
            Console.WriteLine("PASS: new macro without a shortcut, save from an open cell, remove and reassign a shortcut, and reopen.");
        }

        private static void CaptureInEditor(MacroForm form, KeyStroke key, bool forShortcut)
        {
            var request = new KeyCapture(_ => { }, true);
            typeof(MacroForm).GetField("capture", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, request);
            Invoke(form, "AcceptKey", request, key, forShortcut);
        }

        private static void TestMouseActions(string folder)
        {
            var store = new MacroStore(Path.Combine(folder, "clicks", "macros.json"));
            var expected = new[] { MouseButtonId.Left, MouseButtonId.Right, MouseButtonId.Middle, MouseButtonId.Side1, MouseButtonId.Side2 };
            using (var form = new MacroForm(store))
            {
                form.Controls.Find("MacroName", true).Single().Text = "Tecla e cliques";
                var menu = (ContextMenuStrip)typeof(MacroForm).GetField("clickMenu", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                menu.Items[0].PerformClick();
                CaptureInEditor(form, new KeyStroke { VirtualKey = (int)Keys.A }, false);
                for (int index = 1; index < menu.Items.Count; index++) menu.Items[index].PerformClick();

                var grid = (DataGridView)form.Controls.Find("MacroSteps", true).Single();
                grid.Rows[0].Cells[1].Value = "120";
                grid.Rows[0].Cells[2].Value = "9000";
                grid.Rows[0].Cells[3].Value = "60";
                CaptureInEditor(form, new KeyStroke { MouseButton = MouseButtonId.Side1 }, true);
                Assert((bool)Invoke(form, "SaveEditor"), "A mixed sequence can include mouse buttons and a side-button shortcut");
            }

            var saved = store.Load().Single();
            Assert(saved.Steps.Select(step => step.Key.MouseButton).Where(button => button != 0).SequenceEqual(expected), "The five mouse choices survive a save and load");
            Assert(saved.Steps[1].Key.VirtualKey == (int)Keys.A, "Keyboard and mouse actions keep their order");
            Assert(saved.Steps[0].EveryMs == 9000 && saved.Steps[0].PauseAfterReleaseMs == 120 && saved.Steps[0].BurstEveryMs == 60,
                "Mouse actions support the same timing options as a key");
            Assert(saved.Steps[0].Key.CanSend && !saved.Steps[0].Key.CanBind && saved.Shortcut.MouseButton == MouseButtonId.Side1,
                "Adding a primary mouse click does not turn it into a global shortcut");
            VerifyMouseInputPackets(saved.Steps.Where(step => step.Key.MouseButton != 0).Select(step => step.Key).ToArray());

            using (var harness = new Harness())
            {
                harness.Playback.Toggle(saved);
                harness.Until(() => harness.Events.Count == 7, 2000);
                Assert(harness.Events.Take(2).All(tap => tap.MouseButton == MouseButtonId.Left)
                    && harness.Releases.Count == 2 && harness.Releases.All(tap => tap.MouseButton == MouseButtonId.Left),
                    "The periodic click and its additional click both press and release the button");
                Assert(harness.Events.Skip(2).Select(tap => tap.MouseButton).SequenceEqual(new[] { 0, MouseButtonId.Right, MouseButtonId.Middle, MouseButtonId.Side1, MouseButtonId.Side2 }),
                    "The keyboard and remaining mouse clicks play in order after the wait");
            }
            Console.WriteLine("PASS: editor mouse menu, saving/reopening five mouse actions, mixed playback, periodic click and repeated click.");
        }

        private static void VerifyMouseInputPackets(KeyStroke[] clicks)
        {
            var build = typeof(NativeKeyboard).GetMethod("BuildInput", BindingFlags.NonPublic | BindingFlags.Static);
            var downFlags = new uint[] { 0x02, 0x08, 0x20, 0x80, 0x80 };
            var buttonData = new uint[] { 0, 0, 0, 1, 2 };
            for (int index = 0; index < clicks.Length; index++)
            {
                foreach (bool released in new[] { false, true })
                {
                    object packet = build.Invoke(null, new object[] { clicks[index], released });
                    object inputData = packet.GetType().GetField("Data").GetValue(packet);
                    object mouse = inputData.GetType().GetField("Mouse").GetValue(inputData);
                    Assert((uint)packet.GetType().GetField("Type").GetValue(packet) == 0, "Click is packaged as Win32 mouse input");
                    Assert((uint)mouse.GetType().GetField("Flags").GetValue(mouse) == (released ? downFlags[index] << 1 : downFlags[index]),
                        "Down and up events use the correct Win32 flags");
                    Assert((uint)mouse.GetType().GetField("MouseData").GetValue(mouse) == buttonData[index], "Side button events keep the correct button ID");
                    Assert((UIntPtr)mouse.GetType().GetField("ExtraInfo").GetValue(mouse) == NativeKeyboard.PlaybackMarker,
                        "Replayed clicks carry the marker used to ignore our own shortcuts");
                }
            }
        }

        private static void TestStorageAndEditor(string folder)
        {
            Directory.CreateDirectory(folder);
            string legacy = Path.Combine(folder, "macros.json");
            string previous = Path.Combine(folder, "macros-v3.json");
            string current = Path.Combine(folder, "macros-v7.json");
            var macro = Macro(Step(Keys.D1, 100), Step(Keys.D2, 10), Step(Keys.D3, 10), Step(Keys.D4, 10), Step(Keys.D6, 10));
            new MacroStore(legacy).Save(new List<MacroDefinition> { macro });
            var store = new MacroStore(current, previous, legacy);
            Assert(store.Load().Single().Steps.All(step => step.EveryMs == 0), "Legacy macros open as a regular sequence");

            macro.Steps[0].EveryMs = 8000;
            new MacroStore(previous).Save(new List<MacroDefinition> { macro });
            string oldContents = File.ReadAllText(previous);
            Assert(!oldContents.Contains("PauseAfterReleaseMs"), "Previous release fixture does not contain the new field");
            using (var form = new MacroForm(store))
            {
                var grid = (DataGridView)form.Controls.Find("MacroSteps", true).Single();
                Assert(grid.Columns[2].HeaderText == "A cada (ms)", "Independent interval column is available");
                Assert(!grid.Rows[0].Cells[1].ReadOnly && (string)grid.Rows[0].Cells[1].Value == "0", "Old periodic rows default to zero added wait");
                grid.Rows[0].Cells[1].Value = "-5";
                Assert(!(bool)Invoke(form, "SaveEditor"), "Periodic wait cannot be negative");
                grid.EndEdit();
                grid.Rows[0].Cells[1].Value = "250";
                grid.Rows[0].Cells[3].Value = "250";
                Assert(!(bool)Invoke(form, "SaveEditor"), "At least one repeated tap must fit within the wait");
                grid.EndEdit();
                grid.Rows[0].Cells[3].Value = "50";
                grid.Rows[4].Cells[2].Value = "650";
                grid.Rows[4].Cells[2].Value = "";
                Assert((string)grid.Rows[4].Cells[1].FormattedValue == "10", "Changing the repeat mode preserves the visible wait");
                grid.Rows[1].Cells[2].Value = "0";
                Assert(!(bool)Invoke(form, "SaveEditor"), "Independent intervals must be positive");
                grid.EndEdit();
                grid.Rows[1].Cells[2].Value = "";
                grid.Rows[3].Cells[2].Value = "2900";
                grid.Rows[3].Cells[1].Value = "350";
                grid.Rows[3].Cells[3].Value = "60";
                grid.CurrentCell = grid.Rows[3].Cells[0];
                Invoke(form, "MoveStep", -1);
                var shortcutCapture = new KeyCapture(_ => { }, true);
                typeof(MacroForm).GetField("capture", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, shortcutCapture);
                Invoke(form, "AcceptKey", shortcutCapture, new KeyStroke { MouseButton = 2 }, true);
                Assert((bool)Invoke(form, "SaveEditor"), "The edited macro is saved");
                Invoke(form, "ToggleEnabled");
                Assert(store.Load().Single().Disabled, "Disabling by button persists immediately");
                grid.Rows[0].Cells[3].Value = "55";
                Assert((bool)Invoke(form, "SaveEditor") && store.Load().Single().Disabled, "Editing does not re-enable a disabled macro");
            }

            var saved = store.Load().Single();
            Assert(saved.Steps.Select(step => step.Key.VirtualKey).SequenceEqual(new[] { 49, 50, 52, 51, 54 }), "Reordering preserves the steps");
            Assert(saved.Steps.Select(step => step.EveryMs).SequenceEqual(new[] { 8000, 0, 2900, 0, 0 }), "Multiple independent intervals survive saving and reordering");
            Assert(saved.Steps.Select(step => step.PauseAfterReleaseMs).SequenceEqual(new[] { 250, 0, 350, 0, 0 }), "Different added waits survive saving and reordering");
            Assert(saved.Steps.Select(step => step.BurstEveryMs).SequenceEqual(new[] { 55, 0, 60, 0, 0 }), "Burst intervals survive saving and reordering");
            Assert(saved.Shortcut.MouseButton == 2 && saved.Shortcut.CanBind && saved.Shortcut.CanSend, "A saved side button can act as both a shortcut and a sequence step");
            Assert(NativeKeyboard.DisplayName(saved.Shortcut) == "Mouse 5", "Display the standard Windows side-button number");
            Assert(File.ReadAllText(previous) == oldContents, "Saving in the new version preserves the previous data file");
            using (var form = new MacroForm(store))
            {
                var grid = (DataGridView)form.Controls.Find("MacroSteps", true).Single();
                Assert((string)grid.Rows[0].Cells[2].Value == "8000" && (string)grid.Rows[2].Cells[2].Value == "2900", "Reopening the editor restores both intervals");
                Assert((string)grid.Rows[0].Cells[1].Value == "250" && (string)grid.Rows[2].Cells[1].Value == "350", "Reopening the editor restores configured waits");
                Assert((string)grid.Rows[0].Cells[3].Value == "55" && (string)grid.Rows[2].Cells[3].Value == "60", "Reopening the editor restores the burst interval for each key");
                Invoke(form, "ToggleEnabled");
                Assert(!store.Load().Single().Disabled, "Re-enabling is saved without requiring edits");
            }
            Console.WriteLine("PASS: legacy load, editable waits and burst intervals, validation, reordering, enable/disable, saving, and reopening.");
        }

        private static void TestOverlappingCadences()
        {
            const int waitAfterOne = 250;
            var macro = Macro(Step(Keys.D1, 8000, true, waitAfterOne), Step(Keys.D2, 10), Step(Keys.D3, 10), Step(Keys.D4, 10),
                Step(Keys.D6, 10), Step(Keys.Q, 1400, true));

            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                Assert(harness.Events.Count == 1 && harness.Events[0].Key == Keys.D1, "The first periodic key goes down immediately at activation");
                harness.Until(() => harness.Events.Count >= 3, 1000);
                Assert(harness.Events.Take(3).Select(tap => tap.Key).SequenceEqual(new[] { Keys.D1, Keys.Q, Keys.D2 }), "Startup presses precede the sequence");
                Assert(harness.Releases[0].Milliseconds - harness.Events[0].Milliseconds >= 29
                    && harness.Releases[1].Milliseconds <= harness.Events[2].Milliseconds, "Startup keys have time to register and are released before the sequence");
                Assert(harness.Events[1].Milliseconds - harness.Releases[0].Milliseconds >= waitAfterOne - 0.5,
                    "At startup, other periodic keys also wait until the pause after release expires");
                harness.Until(() => harness.Events.Count >= 35, 2000);
                harness.Playback.Toggle(macro);
                int beforePause = harness.Events.Count;
                harness.RunFor(250);
                Assert(harness.Playback.State(macro.Id) == "Pausada" && harness.Events.Count == beforePause, "Pause suspends the complete macro");
                harness.Playback.Toggle(macro);
                Assert(harness.Events.Count == beforePause + 1 && harness.Events[beforePause].Key == Keys.D1, "Key 1 goes down immediately on resume");

                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.D1) >= 3, 10000);
                double periodicDown = harness.Events.Last(tap => tap.Key == Keys.D1).Milliseconds;
                harness.Until(() => harness.Releases.Count(tap => tap.Key == Keys.D1) >= 3, 1500);
                double periodicUp = harness.Releases.Last(tap => tap.Key == Keys.D1).Milliseconds;
                harness.Until(() => harness.Events.Any(tap => tap.Key != Keys.D1 && tap.Key != Keys.Q && tap.Milliseconds >= periodicUp), 1500);
                harness.Playback.Toggle(macro);
                var ones = harness.Events.Where(tap => tap.Key == Keys.D1).ToArray();
                double period = ones[2].Milliseconds - ones[1].Milliseconds;
                Assert(period >= 7950 && period < 8250, "The next tap for key 1 is eight seconds after the resume tap. Actual: " + period);
                Assert(harness.Events.Count(tap => tap.Key == Keys.Q) == 7, "Another periodic key restarts its own cadence on resume");
                Assert(periodicUp - periodicDown >= 19.5 && periodicUp - periodicDown < 90, "The regular periodic tap is brief and has a separate release");
                Assert(!harness.Events.Any(tap => tap.Milliseconds > periodicDown && tap.Milliseconds < periodicUp + waitAfterOne - 0.5),
                    "No other key was sent while 1 was held or during its configured wait after release");

                var sequence = harness.Events.Where(tap => tap.Key != Keys.D1 && tap.Key != Keys.Q).ToArray();
                var expected = new[] { Keys.D2, Keys.D3, Keys.D4, Keys.D6 };
                Assert(sequence.Length >= 600, "The 10 ms cycle ran throughout the eight seconds");
                for (int index = 0; index < sequence.Length; index++) Assert(sequence[index].Key == expected[index % expected.Length], "Sequence order continues across timer events and pauses");
                var gaps = sequence.Zip(sequence.Skip(1), (before, after) => after.Milliseconds - before.Milliseconds).OrderBy(gap => gap).ToArray();
                double median = gaps[gaps.Length / 2];
                Assert(median >= 9.5 && median < 14, "Typical gap stays near 10 ms. Actual: " + median);
                double recovery = sequence.First(tap => tap.Milliseconds >= periodicUp).Milliseconds - periodicUp;
                Assert(recovery >= waitAfterOne - 0.5 && recovery < waitAfterOne + 80, "The next sequence key follows after the configured wait");
                Console.WriteLine("PASS: after releasing 1, the sequence waited {0:F2} ms with {1} ms configured.", recovery, waitAfterOne);
                Console.WriteLine("PASS: 1 immediately on resume and again {0:F1} ms later, {1} sequence taps, median sequence gap {2:F2} ms, and a second independent key.", period, sequence.Length, median);
            }
        }

        private static void TestPauseLongerThanPeriod()
        {
            var macro = Macro(Step(Keys.D1, 90, true, 180), Step(Keys.D3, 10), Step(Keys.D2, 160, true));
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                harness.Until(() => harness.Events.Count >= 4, 1000);
                harness.Playback.Toggle(macro);
                Assert(harness.Events.All(tap => tap.Key == Keys.D1), "An extended wait shelters the calling key from every other input");
                Assert(harness.Events[3].Milliseconds - harness.Events[0].Milliseconds < 340, "The periodic key continues on its own timer");
            }
            Console.WriteLine("PASS: waits longer than a key's interval pause the other keys and preserve its own cadence.");
        }

        private static void TestRepeatedTapsDuringWait()
        {
            var one = Step(Keys.D1, 600, true, 240);
            one.BurstEveryMs = 60;
            var macro = Macro(one, Step(Keys.D2, 10), Step(Keys.D3, 10), Step(Keys.D4, 10), Step(Keys.D6, 10));
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                harness.Until(() => harness.Events.Any(tap => tap.Key == Keys.D2), 1000);
                Assert(harness.Events.Select(tap => tap.Key).Take(5).SequenceEqual(new[] { Keys.D1, Keys.D1, Keys.D1, Keys.D1, Keys.D2 }),
                    "The periodic key is pressed four times before the rest of the sequence starts");
                Assert(harness.Releases.Count == 4 && harness.Releases.All(tap => tap.Key == Keys.D1), "Each extra tap has a separate release");
                for (int index = 0; index < 3; index++)
                {
                    Assert(harness.Releases[index].Milliseconds < harness.Events[index + 1].Milliseconds, "The key is released between taps");
                }
                double wait = harness.Events[4].Milliseconds - harness.Releases[0].Milliseconds;
                Assert(wait >= 239.5 && wait < 320, "Extra taps do not extend the configured wait");

                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.D1) >= 5, 1000);
                var periodic = harness.Events.Where(tap => tap.Key == Keys.D1).ToArray();
                double cycle = periodic[4].Milliseconds - periodic[0].Milliseconds;
                Assert(cycle >= 595 && cycle < 690, "The next cycle keeps its start-to-start interval even with extra taps");
                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.D1) >= 6, 1000);
                harness.Playback.Reset(macro.Id);
                Assert(harness.Releases.Count(tap => tap.Key == Keys.D1) == 6, "Stopping the macro releases an in-flight extra tap");
                int count = harness.Events.Count;
                harness.RunFor(300);
                Assert(harness.Events.Count == count && harness.Playback.State(macro.Id) == "Pronta", "Stopping cancels all remaining taps and sequence events");
                Console.WriteLine("PASS: four taps of 1 before other keys, {0:F1} ms wait, {1:F1} ms main interval, and cancellation during repetition.", wait, cycle);
            }
        }

        private static void TestFastPeriodicDoesNotStarveSequence()
        {
            var macro = Macro(Step(Keys.D1, 1, true), Step(Keys.D2, 1), Step(Keys.D3, 1));
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.D1) >= 10, 2000);
                harness.Playback.Toggle(macro);
                Assert(harness.Events.Count(tap => tap.Key == Keys.D2) >= 4 && harness.Events.Count(tap => tap.Key == Keys.D3) >= 4,
                    "Even very short periodic intervals leave room for the sequence to advance");
            }
            Console.WriteLine("PASS: the sequence keeps advancing with a 1 ms periodic interval.");
        }

        private static void TestSinglePassWithIndependentKeys()
        {
            var steps = Enumerable.Range(0, 40).Select(index => Step(Keys.Q, 7000 + index * 11, true)).ToList();
            steps.Add(Step(Keys.D9, 0));
            steps.Add(Step(Keys.F12, 70, true));
            var macro = Macro(steps.ToArray());
            macro.Repeat = false;

            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                harness.Until(() => harness.Events.Count(tap => tap.Key == Keys.F12) == 3, 3500);
                Assert(harness.Events.Count(tap => tap.Key == Keys.Q) == 40, "Many interval entries all get a distinct initial press");
                Assert(harness.Events.Count(tap => tap.Key == Keys.D9) == 1, "Regular sequence runs once when repeat is off");
                Assert(harness.Playback.State(macro.Id) == "Em execução", "Independent keys stay active after the sequence ends");
                harness.Playback.Reset(macro.Id);
                harness.RunFor(150);
                Assert(harness.Events.Count(tap => tap.Key == Keys.F12) == 3 && harness.Playback.State(macro.Id) == "Pronta", "Reset cancels pending interval taps");
            }
            Console.WriteLine("PASS: 41 independent entries in one macro, including duplicate key rows, single-pass sequence, and reset.");
        }

        private static void TestPauseReleasesFirstKey()
        {
            var macro = Macro(Step(Keys.D1, 8000, true), Step(Keys.D2, 10));
            using (var harness = new Harness())
            {
                harness.Playback.Toggle(macro);
                Assert(harness.Events.Single().Key == Keys.D1 && harness.Releases.Count == 0, "First key is held before pause");
                harness.Playback.Toggle(macro);
                Assert(harness.Releases.Single().Key == Keys.D1, "Pausing immediately releases the first key");
                harness.Playback.Toggle(macro);
                Assert(harness.Events.Count == 2 && harness.Events[1].Key == Keys.D1, "Resuming sends the periodic key again even when paused during its first press");
                harness.Until(() => harness.Events.Count >= 3, 1000);
                Assert(harness.Events[2].Key == Keys.D2, "The sequence continues after the periodic key is released");
            }
            Console.WriteLine("PASS: pausing during the first press releases it, and resuming sends it immediately again.");
        }

        private static object Invoke(MacroForm form, string method, params object[] args)
        {
            return typeof(MacroForm).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, args);
        }

        private static MacroDefinition Macro(params MacroStep[] steps)
        {
            return new MacroDefinition
            {
                Id = Guid.NewGuid(), Name = "Intervalos", Shortcut = new KeyStroke { VirtualKey = (int)Keys.F8 },
                Repeat = true, Steps = steps.ToList()
            };
        }

        private static MacroStep Step(Keys key, int milliseconds, bool independent = false, int waitAfterRelease = 0)
        {
            return new MacroStep
            {
                Key = new KeyStroke { VirtualKey = (int)key }, DelayMs = independent ? 0 : milliseconds,
                EveryMs = independent ? milliseconds : 0, PauseAfterReleaseMs = waitAfterRelease
            };
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class Harness : IDisposable
        {
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
            public readonly List<Tap> Events = new List<Tap>();
            public readonly List<Tap> Releases = new List<Tap>();
            public readonly Playback Playback;

            public Harness()
            {
                Playback = new Playback(queue.Add, () => true, key => Record(Events, key),
                    (key, released) => Record(released ? Releases : Events, key));
                Playback.Failed += message => { throw new InvalidOperationException(message); };
            }

            public void Until(Func<bool> condition, int timeoutMs)
            {
                RunFor(timeoutMs, condition);
                Assert(condition(), "Timed out waiting for scheduled keyboard events");
            }

            public void RunFor(int milliseconds, Func<bool> done = null)
            {
                double end = clock.Elapsed.TotalMilliseconds + milliseconds;
                do
                {
                    Action action;
                    int remaining = Math.Max(1, (int)Math.Ceiling(end - clock.Elapsed.TotalMilliseconds));
                    if (queue.TryTake(out action, remaining)) action();
                    if (done != null && done()) return;
                }
                while (clock.Elapsed.TotalMilliseconds < end);
            }

            public void Dispose() { Playback.Dispose(); }

            private bool Record(List<Tap> events, KeyStroke key)
            {
                events.Add(new Tap { Key = (Keys)key.VirtualKey, MouseButton = key.MouseButton, Milliseconds = clock.Elapsed.TotalMilliseconds });
                return true;
            }
        }

        private sealed class Tap
        {
            public Keys Key;
            public int MouseButton;
            public double Milliseconds;
        }
    }
}
