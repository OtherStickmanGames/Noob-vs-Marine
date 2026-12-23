using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    // Physical loose blocks and detached voxel meshes only. Never affects
    // render visibility, shadow reception, collisions or impact particles.
    internal readonly struct DebrisShadows
    {
        readonly Vector3 eye;
        readonly float rangeSq;

        public DebrisShadows(Camera camera)
        {
            eye = camera.transform.position;
            // Preserve a one-block shadow until the block spans less than
            // 0.85% of the viewport height. Zoom extends the range.
            float range = camera.orthographic ? float.PositiveInfinity :
                Mathf.Max(80f, .5f / (.0085f * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f)));
            rangeSq = range * range;
        }

        public void Apply(MeshRenderer renderer, float span)
        {
            var mode = renderer.shadowCastingMode;
            bool casting = mode != ShadowCastingMode.Off;
            // Keep large silhouettes at every distance. Hysteresis prevents
            // changes on every frame when the camera hovers at the threshold.
            bool show = span >= 4 || (renderer.transform.position - eye).sqrMagnitude <=
                rangeSq * span * span * (casting ? 1.21f : 1f);
            if (show != casting)
                renderer.shadowCastingMode = show ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }
    }
}
