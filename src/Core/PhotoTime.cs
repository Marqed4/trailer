using UnityEngine;

// Frame time helpers: while recording video a fixed step replaces real delta time so output is buttery
// smooth.
namespace Trailer.Core
{
    internal static class PhotoTime
    {
        // Set by video recording; 0 means use Unity's normal delta times. Stock settings.
        public static float FixedStep;

        public static float Unscaled => FixedStep > 0f ? FixedStep : Time.unscaledDeltaTime;

        public static float Scaled => FixedStep > 0f ? FixedStep * Time.timeScale : Time.deltaTime;
    }
}
