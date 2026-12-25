namespace UniGame.UiSystem.Runtime.UiToolkit
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using UnityEngine;

    /// <summary>
    /// Lightweight runtime profiler for UI Toolkit window open phases and TMP text render spikes.
    /// Also hosts the runtime toggle for Step 1 lifecycle optimizations so before/after benchmarks
    /// can be captured in a single Play Mode session.
    /// </summary>
    public static class UiToolkitPerfTrace
    {
        public struct Sample
        {
            public string ViewName;
            public bool WasParked;
            public bool Step1Enabled;
            public double FactoryMs;
            public double PreparePanelMs;
            public double WaitReadyMs;
            public double BindMs;
            public double WarmupMs;
            public double TotalMs;
            public int TotalFrames;
            public int TmpRenderCalls;
            public int TmpRtCreates;
            public double TmpRenderMs;
            public int PickingWalkCount;
            public int PickingNodesTouched;
            public int EndFrame;
        }

        private sealed class ActiveTrace
        {
            public string ViewName;
            public long StartTicks;
            public int StartFrame;
            public double FactoryMs;
            public double PreparePanelMs;
            public double WaitReadyMs;
            public double BindMs;
            public double WarmupMs;
            public int TmpRenderCalls;
            public int TmpRtCreates;
            public double TmpRenderMs;
            public int PickingWalkCount;
            public int PickingNodesTouched;
            public bool Completed;
        }

        private const int MaxSamples = 64;

        private static readonly Dictionary<UnityEngine.Object, ActiveTrace> ActiveByView = new();
        private static readonly List<Sample> Samples = new(MaxSamples);
        private static ActiveTrace _latestOpenTrace;
        private static double _ticksToMs = 1000.0 / Stopwatch.Frequency;

        /// <summary>
        /// When true, logs a single-line breakdown per UI Toolkit window open and collects samples.
        /// Enabled by default in Editor and Development builds; zero cost when false.
        /// </summary>
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public static bool Enabled = true;
#else
        public static bool Enabled = false;
#endif

        /// <summary>
        /// Toggle for Step 1 UI Toolkit lifecycle optimizations (skip ViewFactory SetActive ping-pong,
        /// skip View.OnInitialize yield, cache ApplyPickingMode, park hub tabs instead of closing).
        /// </summary>
        public static bool EnableStep1Optimizations = true;

        /// <summary>Optional log callback toggle (true = Debug.Log one line per window open).</summary>
        public static bool LogEachOpen = true;

        public static IReadOnlyList<Sample> RecentSamples => Samples;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ActiveByView.Clear();
            Samples.Clear();
            _latestOpenTrace = null;
            _ticksToMs = 1000.0 / Stopwatch.Frequency;
        }

        public static void ClearSamples()
        {
            ActiveByView.Clear();
            Samples.Clear();
            _latestOpenTrace = null;
        }

        public static long NowTicks() => Enabled ? Stopwatch.GetTimestamp() : 0L;

        public static double ElapsedMs(long startTicks)
        {
            if (!Enabled || startTicks <= 0L)
                return 0.0;
            return (Stopwatch.GetTimestamp() - startTicks) * _ticksToMs;
        }

        public static void BeginOpen(UnityEngine.Object view, string viewName, long factoryStartTicks, int startFrame, double factoryMs)
        {
            if (!Enabled || view == null)
                return;

            var trace = new ActiveTrace
            {
                ViewName = string.IsNullOrEmpty(viewName) ? view.name : viewName,
                StartTicks = factoryStartTicks > 0L ? factoryStartTicks : Stopwatch.GetTimestamp(),
                StartFrame = startFrame > 0 ? startFrame : Time.frameCount,
                FactoryMs = factoryMs,
            };
            ActiveByView[view] = trace;
            _latestOpenTrace = trace;
        }

        public static void RecordPreparePanel(UnityEngine.Object view, double ms)
        {
            if (!Enabled || view == null) return;
            if (ActiveByView.TryGetValue(view, out var trace))
                trace.PreparePanelMs += ms;
        }

        public static void RecordWaitReady(UnityEngine.Object view, double ms)
        {
            if (!Enabled || view == null) return;
            if (ActiveByView.TryGetValue(view, out var trace))
                trace.WaitReadyMs += ms;
        }

        public static void RecordBind(UnityEngine.Object view, double ms)
        {
            if (!Enabled || view == null) return;
            if (ActiveByView.TryGetValue(view, out var trace))
                trace.BindMs += ms;
        }

        public static void RecordWarmup(UnityEngine.Object view, double ms)
        {
            if (!Enabled || view == null) return;
            if (ActiveByView.TryGetValue(view, out var trace))
                trace.WarmupMs += ms;
        }

        public static void RecordPickingWalk(UnityEngine.Object view, int nodesTouched)
        {
            if (!Enabled || view == null) return;
            if (ActiveByView.TryGetValue(view, out var trace))
            {
                trace.PickingWalkCount++;
                trace.PickingNodesTouched += nodesTouched;
            }
        }

        public static void RecordTmpRender(double ms, bool createdRenderTexture)
        {
            if (!Enabled) return;
            var trace = _latestOpenTrace;
            if (trace == null || trace.Completed)
                return;

            trace.TmpRenderCalls++;
            if (createdRenderTexture)
                trace.TmpRtCreates++;
            trace.TmpRenderMs += ms;
        }

        public static void CompleteOpen(UnityEngine.Object view)
        {
            if (!Enabled || view == null)
                return;

            if (!ActiveByView.TryGetValue(view, out var trace))
                return;

            ActiveByView.Remove(view);
            trace.Completed = true;

            var sample = new Sample
            {
                ViewName = trace.ViewName,
                WasParked = false,
                Step1Enabled = EnableStep1Optimizations,
                FactoryMs = trace.FactoryMs,
                PreparePanelMs = trace.PreparePanelMs,
                WaitReadyMs = trace.WaitReadyMs,
                BindMs = trace.BindMs,
                WarmupMs = trace.WarmupMs,
                TotalMs = (Stopwatch.GetTimestamp() - trace.StartTicks) * _ticksToMs,
                TotalFrames = Math.Max(0, Time.frameCount - trace.StartFrame),
                TmpRenderCalls = trace.TmpRenderCalls,
                TmpRtCreates = trace.TmpRtCreates,
                TmpRenderMs = trace.TmpRenderMs,
                PickingWalkCount = trace.PickingWalkCount,
                PickingNodesTouched = trace.PickingNodesTouched,
                EndFrame = Time.frameCount,
            };

            PushSample(sample);
        }

        public static void RecordInstantUnpark(string viewName, double totalMs)
        {
            if (!Enabled)
                return;

            var sample = new Sample
            {
                ViewName = viewName,
                WasParked = true,
                Step1Enabled = EnableStep1Optimizations,
                TotalMs = totalMs,
                TotalFrames = 0,
                EndFrame = Time.frameCount,
            };

            PushSample(sample);
        }

        private static void PushSample(Sample sample)
        {
            if (Samples.Count >= MaxSamples)
                Samples.RemoveAt(0);
            Samples.Add(sample);

            if (LogEachOpen)
            {
                UnityEngine.Debug.Log(FormatSample(sample));
            }
        }

        public static string FormatSample(Sample s)
        {
            if (s.WasParked)
            {
                return $"[UITK-Perf] {s.ViewName} (UNPARKED) total={s.TotalMs:F2}ms (0f) | tmpSlots=0 rtNew=0";
            }

            return $"[UITK-Perf] {s.ViewName} (step1={(s.Step1Enabled ? 1 : 0)}) total={s.TotalMs:F1}ms ({s.TotalFrames}f) | " +
                   $"factory={s.FactoryMs:F1}ms panel={s.PreparePanelMs:F1}ms ready={s.WaitReadyMs:F1}ms " +
                   $"bind={s.BindMs:F1}ms warmup={s.WarmupMs:F1}ms | " +
                   $"tmp={s.TmpRenderMs:F1}ms ({s.TmpRenderCalls} renders, {s.TmpRtCreates} new RT) | " +
                   $"picking={s.PickingWalkCount}x ({s.PickingNodesTouched} nodes)";
        }

        public static string FormatReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"UITK Perf Report ({Samples.Count} samples, Step1={EnableStep1Optimizations}):");
            for (var i = 0; i < Samples.Count; i++)
                sb.AppendLine(FormatSample(Samples[i]));
            return sb.ToString();
        }
    }
}
