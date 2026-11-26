using Trailer.Core;
using UnityEngine;

// Keeps the free camera out of walls so it doesn't clip into geometry.
namespace Trailer.Camera
{
    // Stops the free camera from noclipping through walls, using sphere casts against world geometry.
    internal static class CameraCollision
    {
        private const float Skin = 0.02f;

        // Off passes through (noclip), Strict stops at the wall, otherwise slides along the hit surface.
        public static Vector3 Resolve(Vector3 from, Vector3 to, CameraCollisionMode mode, float radius)
        {
            if (mode == CameraCollisionMode.Off)
            {
                return to;
            }

            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance < 1e-5f)
            {
                return to;
            }

            int mask = LayersMaskController.HighPolyWithTerrainMask;
            Vector3 dir = delta / distance;
            if (!Physics.SphereCast(from, radius, dir, out RaycastHit hit, distance, mask, QueryTriggerInteraction.Ignore))
            {
                return to;
            }

            // Back off by Skin so the sphere doesn't end up hugging the surface.
            Vector3 allowed = from + dir * Mathf.Max(0f, hit.distance - Skin);
            if (mode == CameraCollisionMode.Strict)
            {
                return allowed;
            }

            // Yank out the part of the move going into the wall to get the slide direction.
            Vector3 slide = Vector3.ProjectOnPlane(to - allowed, hit.normal);
            float slideDistance = slide.magnitude;
            if (slideDistance < 1e-5f)
            {
                return allowed;
            }

            Vector3 slideDir = slide / slideDistance;
            if (Physics.SphereCast(allowed, radius, slideDir, out RaycastHit hit2, slideDistance, mask, QueryTriggerInteraction.Ignore))
            {
                return allowed + slideDir * Mathf.Max(0f, hit2.distance - Skin);
            }
            return allowed + slide;
        }
    }
}
