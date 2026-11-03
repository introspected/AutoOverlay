using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;

namespace AutoOverlay.Overlay
{
    public sealed class OverlayCache(OverlayEngine engine)
    {
        private readonly ConcurrentDictionary<IKey, OverlayInfo> cache = new();
        private int n;

        public void NextFrame(int n, int length)
        {
            this.n = n;
            var limit = length + 1;
            foreach (var key in cache.Keys.Where(p => Math.Abs(p.Frame - n) > limit))
                cache.TryRemove(key, out _);
        }

        public OverlayInfo Align(int frame, Warp warp = null) => Update(
            new AlignKey(frame, warp ?? Warp.Empty),
            _ => engine.AutoAlign(frame, engine.GetConfigs(), warp),
            (_, info) => (new RepeatKey(frame, info), info),
            (_, info) => (new ScanKey(frame, info), info),
            (_, info) => (new DraftKey(frame), info));

        public OverlayInfo Draft(int frame) => Update(new DraftKey(frame), _ =>
        {
            // With color adjustment an intervening stat write can change the input to Align.
            if (engine.ColorAdjust == -1 && engine.Configs.All(p => p.Subpixel == 0 && p.Branches == 1))
            {
                var result = engine.AutoAlign(frame, engine.GetConfigs());
                cache.TryAdd(new AlignKey(frame, Warp.Empty), result);
                return result;
            }
            return engine.AutoAlign(frame, engine.GetConfigs().Peek(p =>
            {
                p.Subpixel = 0;
                p.Branches = 1;
            }));
        });

        public OverlayInfo Repeat(OverlayInfo reference, int frame)
        {
            var existed = engine.OverlayStat[frame];
            return reference.Equals(existed)
                ? existed
                : Update(
                    new RepeatKey(frame, reference),
                    _ => engine.RepeatImpl(reference, frame));
        }

        // Only cache the measured search. A forward Scan does not establish
        // the reverse optimum: its precursor may still be a held transform.
        public OverlayInfo Scan(OverlayInfo precursor, int frame) => Update(
            new ScanKey(frame, precursor),
            _ => engine.ScanImpl(precursor, frame),
            (_, info) => (new RepeatKey(frame, info), info));

        private OverlayInfo Update<TKey>(
        TKey key,
        Func<TKey, OverlayInfo> function,
            params Func<TKey, OverlayInfo, (IKey, OverlayInfo)>[] extras) where TKey : IKey
        {
            var value = cache.GetOrAdd(key, _ =>
            {
                engine.Log(() => $"{n}: {key}");
                var watch = string.IsNullOrEmpty(engine.DebugLog) ? null : Stopwatch.StartNew();
                var info = function(key);
                if (watch != null) engine.WriteDebugLog(typeof(TKey).Name, key.Frame, info, watch.Elapsed);
                return info;
            }).Clone().Also(p => p.FrameNumber = key.Frame);
            foreach (var func in extras)
            {
                var tuple = func(key, value);
                cache[tuple.Item1] = tuple.Item2;
            }
            return value;
        }

        interface IKey
        {
            int Frame { get; }
        }

        sealed record AlignKey(int Frame, Warp Warp) : IKey;

        sealed record DraftKey(int Frame) : IKey;

        sealed record RepeatKey(int Frame, OverlayInfo Reference) : IKey;

        sealed record ScanKey(int Frame, OverlayInfo Precursor) : IKey;
    }
}
