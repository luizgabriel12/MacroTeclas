using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MacroTeclas
{
    internal sealed class Playback : IDisposable
    {
        private const double StartupHoldMs = 30;
        private const double PeriodicHoldMs = 20;

        private sealed class Position
        {
            public readonly MacroDefinition Macro;
            public readonly SortedSet<ScheduledTap> Periodic = new SortedSet<ScheduledTap>();
            public readonly List<MacroStep> Sequence = new List<MacroStep>();
            public bool Running;
            public double StartedAt;
            public double WakeAt;
            public int NextStep;
            public double SequenceDueMs;
            public double ElapsedMs;
            public ScheduledTap PausingOtherKeys;
            public double OtherKeysResumeAt;
            public double NextBurstAt;
            public KeyStroke PeriodicKeyDown;
            public double ReleaseAt;
            public bool BurstPress;
            public int WaitingForInput;

            public Position(MacroDefinition macro)
            {
                Macro = macro;
                for (int index = 0; index < macro.Steps.Count; index++)
                {
                    var step = macro.Steps[index];
                    if (step.EveryMs == 0) Sequence.Add(step);
                    else Periodic.Add(new ScheduledTap(step, index));
                }

                SequenceDueMs = Sequence.Count == 0 ? double.PositiveInfinity : 0;
            }

            public void RestartPeriodicKeys()
            {
                PausingOtherKeys = null;
                var pending = new List<ScheduledTap>();
                foreach (var tap in Periodic)
                {
                    if (!tap.IsStartupTap) pending.Add(tap);
                }

                foreach (var tap in pending)
                {
                    Periodic.Remove(tap);
                    tap.DueMs = 0;
                    Periodic.Add(tap);
                }
            }
        }

        private sealed class ScheduledTap : IComparable<ScheduledTap>
        {
            public readonly MacroStep Step;
            public readonly int Order;
            public double DueMs;
            public bool IsStartupTap { get { return DueMs == 0; } }

            public ScheduledTap(MacroStep step, int order)
            {
                Step = step;
                Order = order;
            }

            public int CompareTo(ScheduledTap other)
            {
                int byTime = DueMs.CompareTo(other.DueMs);
                return byTime != 0 ? byTime : Order.CompareTo(other.Order);
            }
        }

        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly PlaybackTimer timer;
        private readonly Func<bool> hasTarget;
        private readonly Func<KeyStroke, bool> tapKey;
        private readonly Func<KeyStroke, bool, bool> setKeyState;
        private readonly Dictionary<Guid, Position> positions = new Dictionary<Guid, Position>();
        private readonly List<Position> running = new List<Position>();
        private readonly Dictionary<int, Position> heldInputs = new Dictionary<int, Position>();
        private bool disposed;

        public event Action Changed;
        public event Action<string> Failed;

        public Playback(Action<Action> dispatch)
            : this(dispatch, NativeKeyboard.HasPlaybackTarget, NativeKeyboard.TryTap, NativeKeyboard.TrySetInputState)
        {
        }

        internal Playback(Action<Action> dispatch, Func<bool> hasTarget, Func<KeyStroke, bool> tapKey, Func<KeyStroke, bool, bool> setKeyState)
        {
            this.hasTarget = hasTarget;
            this.tapKey = tapKey;
            this.setKeyState = setKeyState;
            timer = new PlaybackTimer(() => dispatch(Tick));
        }

        public string State(Guid id)
        {
            Position position;
            if (!positions.TryGetValue(id, out position)) return "Pronta";
            return position.Running ? "Em execução" : "Pausada";
        }

        public void Toggle(MacroDefinition macro)
        {
            Position position;
            positions.TryGetValue(macro.Id, out position);
            if (position != null && position.Running)
            {
                Pause(position);
                ScheduleNextTick();
                return;
            }

            if (!hasTarget()) return;

            if (position != null) position.RestartPeriodicKeys();
            else
            {
                position = new Position(macro);
                positions.Add(macro.Id, position);
            }

            position.StartedAt = Now;
            position.Running = true;
            running.Add(position);
            NotifyChanged();
            Pump(position);
            ScheduleNextTick();
        }

        public void PauseAll()
        {
            if (running.Count == 0) return;
            timer.Cancel();
            while (running.Count != 0) StopRunning(running[running.Count - 1]);
            NotifyChanged();
        }

        public void Reset(Guid id)
        {
            Position position;
            if (!positions.TryGetValue(id, out position)) return;

            if (position.Running) StopRunning(position);
            positions.Remove(id);
            ScheduleNextTick();
            NotifyChanged();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Dispose();
            foreach (var owner in new List<Position>(heldInputs.Values)) ReleasePeriodicKey(owner);
            heldInputs.Clear();
            running.Clear();
            positions.Clear();
        }

        private double Now { get { return clock.Elapsed.TotalMilliseconds; } }

        private double ActiveTime(Position position)
        {
            return position.ElapsedMs + Now - position.StartedAt;
        }

        private void StopRunning(Position position)
        {
            position.ElapsedMs = ActiveTime(position);
            position.Running = false;
            position.WaitingForInput = 0;
            running.Remove(position);
            ReleasePeriodicKey(position);
        }

        private void Pause(Position position)
        {
            StopRunning(position);
            NotifyChanged();
        }

        private void Tick()
        {
            if (disposed) return;

            // A macro can remove itself from running when it finishes or pauses.
            for (int index = running.Count - 1; index >= 0; index--)
            {
                Position position = running[index];
                if (position.WakeAt <= Now) Pump(position);
            }
            ScheduleNextTick();
        }

        private void Pump(Position position)
        {
            position.WaitingForInput = 0;
            bool justReleased = position.PeriodicKeyDown != null;
            if (justReleased)
            {
                int releasedInput = OutputIdentity(position.PeriodicKeyDown);
                if (Now < position.ReleaseAt)
                {
                    position.WakeAt = position.ReleaseAt;
                    return;
                }
                if (!ReleasePeriodicKey(position))
                {
                    ReportFailure(position, "Não foi possível soltar a tecla ou o botão do mouse.");
                    return;
                }
                if (position.PausingOtherKeys != null && !position.BurstPress)
                {
                    var step = position.PausingOtherKeys.Step;
                    double elapsed = ActiveTime(position);
                    position.OtherKeysResumeAt = elapsed + step.PauseAfterReleaseMs;
                    position.NextBurstAt = step.BurstEveryMs == 0 ? double.PositiveInfinity : elapsed + step.BurstEveryMs;
                }
                if (running.Exists(other => other.WaitingForInput == releasedInput))
                {
                    // Let a waiting macro use the input before this macro can press it again.
                    WakeAfter(position, 1);
                    return;
                }
            }

            if (position.PausingOtherKeys != null)
            {
                double elapsed = ActiveTime(position);
                if (elapsed < position.OtherKeysResumeAt)
                {
                    PumpKeyWait(position, elapsed);
                    return;
                }

                position.PausingOtherKeys = null;
                justReleased = true;
            }

            // Bound each batch so zero-delay sequences still leave time for a pause or a window change.
            for (int count = 0; count < 16; count++)
            {
                double elapsed = ActiveTime(position);
                var periodic = position.Periodic.Min;
                bool periodicDue = periodic != null && periodic.DueMs <= elapsed;
                bool sequenceDue = position.SequenceDueMs <= elapsed;
                if (!periodicDue && !sequenceDue) break;

                if (!hasTarget())
                {
                    Pause(position);
                    return;
                }

                // A due sequence key gets a turn between overlapping periodic presses.
                if (periodicDue && (periodic.IsStartupTap || !sequenceDue || !justReleased))
                {
                    PressPeriodicKey(position, periodic);
                    return;
                }

                var step = position.Sequence[position.NextStep];
                if (WaitForHeldInput(position, step.Key)) return;
                if (!tapKey(step.Key))
                {
                    ReportFailure(position, "Não foi possível executar a ação na janela de destino.");
                    return;
                }

                AdvanceSequence(position, step);
                justReleased = false;
            }

            var nextPeriodic = position.Periodic.Min;
            double nextDue = nextPeriodic == null ? position.SequenceDueMs : Math.Min(nextPeriodic.DueMs, position.SequenceDueMs);
            if (double.IsPositiveInfinity(nextDue))
            {
                running.Remove(position);
                positions.Remove(position.Macro.Id);
                NotifyChanged();
            }
            else WakeAfter(position, nextDue - ActiveTime(position));
        }

        private void PressPeriodicKey(Position position, ScheduledTap tap)
        {
            var step = tap.Step;
            double hold = tap.IsStartupTap ? StartupHoldMs : Math.Min(PeriodicHoldMs, Math.Max(1, step.EveryMs - 1));
            if (!HoldPeriodicKey(position, step.Key, hold, false)) return;
            position.PausingOtherKeys = step.PauseAfterReleaseMs > 0 ? tap : null;

            // Anchor the first interval at key-down and skip ticks missed while the app is busy.
            position.Periodic.Remove(tap);
            double time = ActiveTime(position);
            double anchor = tap.IsStartupTap ? time : tap.DueMs;
            double periods = Math.Floor((time - anchor) / step.EveryMs) + 1;
            tap.DueMs = anchor + periods * step.EveryMs;
            position.Periodic.Add(tap);
        }

        private void PumpKeyWait(Position position, double elapsed)
        {
            var periodic = position.PausingOtherKeys;
            if (periodic.DueMs <= elapsed)
            {
                if (hasTarget()) PressPeriodicKey(position, periodic);
                else Pause(position);
                return;
            }

            // Additional taps fit entirely inside the existing wait and leave the main interval anchored.
            double boundary = Math.Min(periodic.DueMs, position.OtherKeysResumeAt);
            double burstAt = position.NextBurstAt;
            if (Math.Max(burstAt, elapsed) + 1 > boundary)
            {
                WakeAfter(position, boundary - elapsed);
                return;
            }
            if (burstAt > elapsed)
            {
                WakeAfter(position, burstAt - elapsed);
                return;
            }
            if (!hasTarget())
            {
                Pause(position);
                return;
            }

            int interval = periodic.Step.BurstEveryMs;
            double hold = Math.Min(Math.Min(PeriodicHoldMs, Math.Max(1, interval - 1)), boundary - ActiveTime(position));
            if (hold < 1)
            {
                WakeAfter(position, boundary - ActiveTime(position));
                return;
            }
            if (!HoldPeriodicKey(position, periodic.Step.Key, hold, true)) return;

            double periods = Math.Floor((ActiveTime(position) - burstAt) / interval) + 1;
            position.NextBurstAt = burstAt + periods * interval;
        }

        private bool HoldPeriodicKey(Position position, KeyStroke key, double milliseconds, bool additionalTap)
        {
            if (WaitForHeldInput(position, key)) return false;
            if (!setKeyState(key, false))
            {
                ReportFailure(position, "Não foi possível pressionar a tecla ou o botão do mouse.");
                return false;
            }
            position.PeriodicKeyDown = key;
            position.ReleaseAt = Now + milliseconds;
            position.WakeAt = position.ReleaseAt;
            position.BurstPress = additionalTap;
            heldInputs.Add(OutputIdentity(key), position);
            return true;
        }

        private bool ReleasePeriodicKey(Position position)
        {
            KeyStroke key = position.PeriodicKeyDown;
            if (key == null) return true;
            if (!setKeyState(key, true)) return false;
            int identity = OutputIdentity(key);
            heldInputs.Remove(identity);
            position.PeriodicKeyDown = null;
            foreach (var waiting in running)
            {
                if (waiting.WaitingForInput == identity) waiting.WakeAt = Now;
            }
            return true;
        }

        private bool WaitForHeldInput(Position position, KeyStroke key)
        {
            Position owner;
            int identity = OutputIdentity(key);
            if (!heldInputs.TryGetValue(identity, out owner)) return false;
            if (!owner.Running && ReleasePeriodicKey(owner)) return false;

            position.WaitingForInput = identity;
            WakeAfter(position, owner.Running ? owner.ReleaseAt - Now : PeriodicHoldMs);
            return true;
        }

        private static int OutputIdentity(KeyStroke key)
        {
            return key.MouseButton == 0 ? key.VirtualKey : key.Identity;
        }

        private void WakeAfter(Position position, double milliseconds)
        {
            position.WakeAt = Now + Math.Max(1, milliseconds);
        }

        private void ScheduleNextTick()
        {
            if (disposed) return;
            if (running.Count == 0)
            {
                timer.Cancel();
                return;
            }

            double wakeAt = double.PositiveInfinity;
            foreach (var position in running) wakeAt = Math.Min(position.WakeAt, wakeAt);
            if (!timer.Schedule(wakeAt - Now))
            {
                PauseAll();
                if (Failed != null) Failed("O Windows não conseguiu programar o próximo intervalo.");
            }
        }

        private void AdvanceSequence(Position position, MacroStep step)
        {
            position.NextStep++;
            if (position.NextStep == position.Sequence.Count)
            {
                if (!position.Macro.Repeat)
                {
                    position.SequenceDueMs = double.PositiveInfinity;
                    return;
                }
                position.NextStep = 0;
            }

            position.SequenceDueMs = ActiveTime(position) + step.DelayMs;
        }

        private void ReportFailure(Position position, string message)
        {
            Pause(position);
            if (Failed != null) Failed("“" + position.Macro.Name + "” — " + message);
        }

        private void NotifyChanged()
        {
            if (Changed != null) Changed();
        }
    }
}
