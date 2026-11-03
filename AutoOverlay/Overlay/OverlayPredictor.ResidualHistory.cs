using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoOverlay.Overlay
{
    public sealed partial class OverlayPredictor
    {
        /// <summary>
        /// Robust log-residual baseline + clipped one-sided CUSUM + Theil-Sen trend.
        /// No video operations. Baseline is frozen until a diagnostic rejects motion;
        /// otherwise a slow pan would be learned away as a changing background level.
        /// Thresholds are engineering defaults, not IID significance/p-values.
        /// </summary>
        internal sealed class ResidualHistory
        {
            private const int MinimumObservations = 6;
            private const double NumericalFloor = 1e-9;
            private const double MinimumNoise = 0.002;
            private const double EvidenceClip = 3, EvidenceDrift = 0.5, EvidenceThreshold = 8;
            private const double TrendResidualThreshold = 1.5, TrendNoiseThreshold = 2;
            private const double LevelNoiseThreshold = 3;
            // Normal-distribution consistency factor for median absolute deviation.
            private const double MadNormalization = 1.4826;
            private readonly List<double> recent = new();
            private readonly double bias;
            private double center, noise;
            private bool ready;
            public int Capacity { get; }
            public bool Ready => ready;
            public double Evidence { get; private set; }
            public bool AccumulatedShift => Evidence >= EvidenceThreshold;

            public ResidualHistory(int window, double bias)
            {
                Capacity = Math.Max(0, window);
                this.bias = Math.Max(NumericalFloor, bias);
            }

            public bool Observe(double diff)
            {
                if (!Valid(diff)) return true;
                var value = Math.Log(diff + bias);
                recent.Add(value);
                if (recent.Count > Capacity) recent.RemoveAt(0);
                if (!ready)
                {
                    if (recent.Count >= MinimumObservations) Rebase();
                    return false;
                }
                var residual = (value - center) / noise;
                Evidence = Math.Max(0, Evidence + Math.Max(-EvidenceClip, Math.Min(EvidenceClip, residual)) - EvidenceDrift);
                if (AccumulatedShift) return true;
                // A robust trend uses all pairs, not the telescoping sum last-first.
                var sample = recent.ToArray();
                if (sample.Length < MinimumObservations || residual < TrendResidualThreshold) return false;
                var slopes = new List<double>();
                for (var i = 0; i < sample.Length; i++)
                    for (var j = i + 1; j < sample.Length; j++)
                        slopes.Add((sample[j] - sample[i]) / (j - i));
                var half = sample.Length / 2;
                return Median(slopes) * (sample.Length - 1) > TrendNoiseThreshold * noise
                       && Median(sample.Skip(half)) - Median(sample.Take(half)) > noise;
            }

            public void Rebase()
            {
                if (recent.Count == 0) return;
                center = Median(recent);
                noise = Math.Max(MinimumNoise, MadNormalization * Median(recent.Select(p => Math.Abs(p - center))));
                Evidence = 0;
                ready = recent.Count >= MinimumObservations;
            }

            private double LevelThreshold(double tolerance) => Math.Max(LevelNoiseThreshold * noise, Math.Log(1 + tolerance));

            public bool UnexpectedRise(double diff, double tolerance) => ready && Valid(diff)
                && Math.Log(diff + bias) - center > LevelThreshold(tolerance);

            // Confirm an existing alarm without observing a future sample twice.
            // CUSUM needs continued positive evidence; a trend needs the same
            // residual strength which admitted the current trend observation.
            public bool SupportsRise(double diff) => ready && Valid(diff)
                && (Math.Log(diff + bias) - center) / noise
                    >= (AccumulatedShift ? EvidenceDrift : TrendResidualThreshold);

            public int LevelShift(double diff, double tolerance)
            {
                if (!ready || !Valid(diff)) return 0;
                var delta = Math.Log(diff + bias) - center;
                return Math.Abs(delta) > LevelThreshold(tolerance)
                    ? Math.Sign(delta) : 0;
            }

            // A short scene can end before the full trend baseline is ready.
            // Use only preceding observations for this provisional diagnostic;
            // do not seed CUSUM or learn the candidate change into its baseline.
            public int ProvisionalLevelShift(double diff)
            {
                if (ready) return LevelShift(diff, 0);
                if (recent.Count == 0 || !Valid(diff)) return 0;
                var location = Median(recent);
                var spread = Math.Max(MinimumNoise,
                    MadNormalization * Median(recent.Select(p => Math.Abs(p - location))));
                var delta = Math.Log(diff + bias) - location;
                return Math.Abs(delta) > LevelNoiseThreshold * spread ? Math.Sign(delta) : 0;
            }

            public void Clear()
            {
                recent.Clear();
                ready = false;
                Evidence = 0;
            }

            internal static double Median(IEnumerable<double> values)
            {
                var sorted = values.OrderBy(p => p).ToArray();
                var mid = sorted.Length / 2;
                return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
            }
        }
    }
}
