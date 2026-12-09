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
            public readonly SortedSet<ScheduledTap> Periodic = new SortedSet<ScheduledTap>();
            public readonly List<MacroStep> Sequence = new List<MacroStep>();
            public int NextStep;
            public double SequenceDueMs;
            public double ElapsedMs;
            public ScheduledTap PausingOtherKeys;
            public double OtherKeysResumeAt;
            public double NextBurstAt;

            public Position(MacroDefinition macro)
            {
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
        private MacroDefinition active;
        private Position position;
        private double startedAt;
        private KeyStroke periodicKeyDown;
        private double releaseAt;
        private bool burstPress;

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
            timer = new PlaybackTimer(() => dispatch(Pump));
        }

        public string State(Guid id)
        {
            if (active != null && active.Id == id) return "Em execução";
            return positions.ContainsKey(id) ? "Pausada" : "Pronta";
        }

        public void Toggle(MacroDefinition macro)
        {
            if (active != null && active.Id == macro.Id)
            {
                Pause();
                return;
            }

            if (!hasTarget()) return;
            Pause();

            active = macro;
            if (positions.TryGetValue(macro.Id, out position)) position.RestartPeriodicKeys();
            else
            {
                position = new Position(macro);
                positions.Add(macro.Id, position);
            }

            startedAt = Now;
            NotifyChanged();
            Pump();
        }

        public void Pause()
        {
            if (active == null) return;
            timer.Cancel();
            position.ElapsedMs = ActiveTime;
            active = null;
            position = null;
            ReleasePeriodicKey();
            NotifyChanged();
        }

        public void Reset(Guid id)
        {
            if (active != null && active.Id == id) Pause();
            if (positions.Remove(id)) NotifyChanged();
        }

        public void Dispose()
        {
            active = null;
            ReleasePeriodicKey();
            timer.Dispose();
        }

        private double Now { get { return clock.Elapsed.TotalMilliseconds; } }
        private double ActiveTime { get { return position.ElapsedMs + Now - startedAt; } }

        private void Pump()
        {
            if (active == null) return;
            bool justReleased = periodicKeyDown != null;
            if (justReleased)
            {
                if (Now < releaseAt)
                {
                    Schedule(releaseAt - Now);
                    return;
                }
                if (!ReleasePeriodicKey())
                {
                    ReportFailure("Não foi possível soltar a tecla ou o botão do mouse.");
                    return;
                }
                if (position.PausingOtherKeys != null && !burstPress)
                {
                    var step = position.PausingOtherKeys.Step;
                    double elapsed = ActiveTime;
                    position.OtherKeysResumeAt = elapsed + step.PauseAfterReleaseMs;
                    position.NextBurstAt = step.BurstEveryMs == 0 ? double.PositiveInfinity : elapsed + step.BurstEveryMs;
                }
            }

            if (position.PausingOtherKeys != null)
            {
                double elapsed = ActiveTime;
                if (elapsed < position.OtherKeysResumeAt)
                {
                    PumpKeyWait(elapsed);
                    return;
                }

                position.PausingOtherKeys = null;
                justReleased = true;
            }

            // Bound each batch so zero-delay sequences still leave time for a pause or a window change.
            for (int count = 0; count < 16; count++)
            {
                double elapsed = ActiveTime;
                var periodic = position.Periodic.Min;
                bool periodicDue = periodic != null && periodic.DueMs <= elapsed;
                bool sequenceDue = position.SequenceDueMs <= elapsed;
                if (!periodicDue && !sequenceDue) break;

                if (!hasTarget())
                {
                    Pause();
                    return;
                }

                // A due sequence key gets a turn between overlapping periodic presses.
                if (periodicDue && (periodic.IsStartupTap || !sequenceDue || !justReleased))
                {
                    PressPeriodicKey(periodic);
                    return;
                }

                var step = position.Sequence[position.NextStep];
                if (!tapKey(step.Key))
                {
                    ReportFailure("Não foi possível executar a ação na janela de destino.");
                    return;
                }

                AdvanceSequence(step);
                justReleased = false;
            }

            var nextPeriodic = position.Periodic.Min;
            double nextDue = nextPeriodic == null ? position.SequenceDueMs : Math.Min(nextPeriodic.DueMs, position.SequenceDueMs);
            if (double.IsPositiveInfinity(nextDue))
            {
                positions.Remove(active.Id);
                active = null;
                position = null;
                NotifyChanged();
            }
            else Schedule(nextDue - ActiveTime);
        }

        private void PressPeriodicKey(ScheduledTap tap)
        {
            var step = tap.Step;
            double hold = tap.IsStartupTap ? StartupHoldMs : Math.Min(PeriodicHoldMs, Math.Max(1, step.EveryMs - 1));
            if (!HoldPeriodicKey(step.Key, hold, false)) return;
            position.PausingOtherKeys = step.PauseAfterReleaseMs > 0 ? tap : null;

            // Anchor the first interval at key-down and skip ticks missed while the app is busy.
            position.Periodic.Remove(tap);
            double time = ActiveTime;
            double anchor = tap.IsStartupTap ? time : tap.DueMs;
            double periods = Math.Floor((time - anchor) / step.EveryMs) + 1;
            tap.DueMs = anchor + periods * step.EveryMs;
            position.Periodic.Add(tap);
            Schedule(releaseAt - Now);
        }

        private void PumpKeyWait(double elapsed)
        {
            var periodic = position.PausingOtherKeys;
            if (periodic.DueMs <= elapsed)
            {
                if (hasTarget()) PressPeriodicKey(periodic);
                else Pause();
                return;
            }

            // Additional taps fit entirely inside the existing wait and leave the main interval anchored.
            double boundary = Math.Min(periodic.DueMs, position.OtherKeysResumeAt);
            double burstAt = position.NextBurstAt;
            if (Math.Max(burstAt, elapsed) + 1 > boundary)
            {
                Schedule(boundary - elapsed);
                return;
            }
            if (burstAt > elapsed)
            {
                Schedule(burstAt - elapsed);
                return;
            }
            if (!hasTarget())
            {
                Pause();
                return;
            }

            int interval = periodic.Step.BurstEveryMs;
            double hold = Math.Min(Math.Min(PeriodicHoldMs, Math.Max(1, interval - 1)), boundary - ActiveTime);
            if (hold < 1)
            {
                Schedule(boundary - ActiveTime);
                return;
            }
            if (!HoldPeriodicKey(periodic.Step.Key, hold, true)) return;

            double periods = Math.Floor((ActiveTime - burstAt) / interval) + 1;
            position.NextBurstAt = burstAt + periods * interval;
            Schedule(releaseAt - Now);
        }

        private bool HoldPeriodicKey(KeyStroke key, double milliseconds, bool additionalTap)
        {
            if (!setKeyState(key, false))
            {
                ReportFailure("Não foi possível pressionar a tecla ou o botão do mouse.");
                return false;
            }
            periodicKeyDown = key;
            releaseAt = Now + milliseconds;
            burstPress = additionalTap;
            return true;
        }

        private bool ReleasePeriodicKey()
        {
            if (periodicKeyDown == null) return true;
            if (!setKeyState(periodicKeyDown, true)) return false;
            periodicKeyDown = null;
            return true;
        }

        private void Schedule(double milliseconds)
        {
            if (!timer.Schedule(milliseconds))
            {
                ReportFailure("O Windows não conseguiu programar o próximo intervalo.");
            }
        }

        private void AdvanceSequence(MacroStep step)
        {
            position.NextStep++;
            if (position.NextStep == position.Sequence.Count)
            {
                if (!active.Repeat)
                {
                    position.SequenceDueMs = double.PositiveInfinity;
                    return;
                }
                position.NextStep = 0;
            }

            position.SequenceDueMs = ActiveTime + step.DelayMs;
        }

        private void ReportFailure(string message)
        {
            Pause();
            if (Failed != null) Failed(message);
        }

        private void NotifyChanged()
        {
            if (Changed != null) Changed();
        }
    }
}
