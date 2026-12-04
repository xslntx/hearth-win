using System;

namespace Hearth.Calls
{
    /// <summary>
    /// Which camera mode to ask for, and how good it should look. The web client
    /// has had this since Control Panel &gt; Sounds and Notifications &gt; Camera;
    /// the Windows client always asked for "the fastest mode near 640x360" with no
    /// way to change it, which is wrong on a camera that can do better and wrong
    /// on a slow connection that cannot carry it.
    ///
    /// The choice is stored as an index (the way the other options are) and only
    /// affects this person's own outgoing camera: nobody else's picture changes.
    ///
    /// The decision itself is a pure function so it can be checked without a
    /// camera attached (see SelfTests).
    /// </summary>
    public static class CamQuality
    {
        /// <summary>Auto keeps the old behaviour exactly: the fastest mode near 640x360.</summary>
        public const int Auto = 0;
        public const int High = 1;
        public const int Standard = 2;
        public const int Saver = 3;

        public static readonly string[] Labels = new string[]
        {
            "Automatic (recommended)",
            "High - 720p, 30 pictures a second",
            "Standard - 540p, 30 pictures a second",
            "Data saver - 360p, 15 pictures a second",
        };

        public static readonly string[] ShortLabels = new string[]
        {
            "Automatic", "High", "Standard", "Data saver",
        };

        public static int Clamp(int quality)
        {
            return quality < Auto || quality > Saver ? Auto : quality;
        }

        /// <summary>Width the mode should be near.</summary>
        public static int TargetWidth(int quality)
        {
            switch (Clamp(quality))
            {
                case High: return 1280;
                case Standard: return 960;
                default: return 640; // Auto and Data saver
            }
        }

        /// <summary>Height the mode should be near.</summary>
        public static int TargetHeight(int quality)
        {
            switch (Clamp(quality))
            {
                case High: return 720;
                case Standard: return 540;
                default: return 360; // Auto and Data saver
            }
        }

        /// <summary>
        /// The frame rate to ask the camera for. This is also the cap written into
        /// AvgTimePerFrame, so "Data saver" really does ask for 15 a second.
        /// </summary>
        public static int TargetFps(int quality)
        {
            return Clamp(quality) == Saver ? 15 : 30;
        }

        /// <summary>
        /// How good a camera mode is for this choice. Higher wins. Frame rate is
        /// capped at what was asked for (a 60 fps mode is no better than a 30 fps
        /// one when 30 is the target), then the size closest to the target wins,
        /// and a mode smaller than the target is preferred over a bigger one:
        /// sending a picture the connection cannot carry looks worse than a
        /// smaller one, and the call scales down from here anyway.
        /// </summary>
        public static double Score(int width, int height, double fps, int quality)
        {
            if (width < 320 || height < 180 || fps <= 0)
            {
                return double.NegativeInfinity;
            }
            int q = Clamp(quality);
            double wanted = TargetFps(q);
            double rate = Math.Min(fps, wanted);
            long target = (long)TargetWidth(q) * TargetHeight(q);
            long actual = (long)width * height;
            double sizePenalty = actual > target
                ? Math.Abs((double)(actual - target)) / 8.0   // over the target costs more
                : Math.Abs((double)(actual - target)) / 20.0; // under it is cheaper
            return rate * 1000000.0 - sizePenalty;
        }

        /// <summary>The longest frame interval to allow, in 100 ns units, for the asked-for rate.</summary>
        public static long MaxFrameInterval(int quality)
        {
            return 10000000L / TargetFps(quality);
        }
    }
}
