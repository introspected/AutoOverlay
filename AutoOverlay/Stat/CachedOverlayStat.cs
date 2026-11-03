using System;
using System.Collections.Generic;

namespace AutoOverlay
{
    /// <summary>A bounded sliding cache that owns and disposes the wrapped stat.</summary>
    public sealed class CachedOverlayStat(IOverlayStat stat, int size = OverlayConst.ENGINE_TOTAL_FRAMES) : IOverlayStat
    {
        private readonly IOverlayStat stat = stat ?? throw new ArgumentNullException(nameof(stat));
        private readonly OverlayInfo[] cache = size > 0
            ? new OverlayInfo[size]
            : throw new ArgumentOutOfRangeException(nameof(size), "Cache size must be positive.");
        private long? cacheWindowStart;

        public IEnumerable<OverlayInfo> Frames
        {
            get
            {
                lock (cache)
                {
                    foreach (var info in stat.Frames)
                        yield return info;
                }
            }
        }

        public OverlayInfo this[int frameNumber]
        {
            get
            {
                lock (cache)
                {
                    if (cacheWindowStart is { } firstFrame)
                    {
                        var lastFrame = firstFrame + cache.Length - 1;
                        if (frameNumber > lastFrame)
                        {
                            ClearCacheRange(firstFrame, frameNumber - lastFrame);
                            cacheWindowStart = (long)frameNumber - cache.Length + 1;
                        }
                        else if (frameNumber < firstFrame)
                        {
                            ClearCacheRange((long)frameNumber + cache.Length, firstFrame - frameNumber);
                            cacheWindowStart = frameNumber;
                        }
                    }
                    else
                        cacheWindowStart = (long)frameNumber - cache.Length / 2;
                    var index = CacheIndex(frameNumber);
                    var cached = cache[index];
                    if (cached != null && cached.FrameNumber == frameNumber)
                        return cached.Clone();
                    var info = stat[frameNumber];
                    if (info != null)
                        cache[index] = info.Clone();
                    return info;
                }
            }
            set
            {
                lock (cache)
                {
                    InvalidateCache(frameNumber);
                    stat[frameNumber] = value;
                }
            }
        }

        public void Save(params OverlayInfo[] infoList)
        {
            lock (cache)
            {
                foreach (var info in infoList)
                    InvalidateCache(info.FrameNumber);
                stat.Save(infoList);
            }
        }

        private int CacheIndex(long frameNumber)
        {
            var index = frameNumber % cache.Length;
            return (int)(index < 0 ? index + cache.Length : index);
        }

        private void ClearCacheRange(long firstFrame, long count)
        {
            if (count >= cache.Length)
            {
                Array.Clear(cache, 0, cache.Length);
                return;
            }

            // Consecutive frame numbers occupy consecutive slots, wrapping at the array end.
            var index = CacheIndex(firstFrame);
            var firstCount = Math.Min((int)count, cache.Length - index);
            Array.Clear(cache, index, firstCount);
            if (count > firstCount)
                Array.Clear(cache, 0, (int)count - firstCount);
        }

        private void InvalidateCache(int frameNumber)
        {
            var index = CacheIndex(frameNumber);
            if (cache[index]?.FrameNumber == frameNumber)
                cache[index] = null;
        }

        public void Dispose()
        {
            lock (cache)
            {
                Array.Clear(cache, 0, cache.Length);
                cacheWindowStart = null;
                stat.Dispose();
            }
        }
    }
}
