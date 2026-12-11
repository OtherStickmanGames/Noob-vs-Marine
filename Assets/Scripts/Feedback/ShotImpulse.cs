using Cinemachine;
using UnityEngine;

public sealed class ShotImpulse : CinemachineExtension
{
    const float ShotPitch = .045f;
    const float Rise = .035f;
    const float Return = .105f;
    float shotTime = -1, startPitch;
    float blast = -1, strength;

    public void Kick()
    {
        if (!ShotFeedback.Shake) return;
        // Continue from the current offset without stacking or snapping on rapid shots.
        startPitch = PitchAt(Time.time);
        shotTime = Time.time;
    }

    float PitchAt(float now)
    {
        float elapsed = now - shotTime;
        if (elapsed >= Rise + Return) return 0;
        return elapsed < Rise
            ? Mathf.SmoothStep(startPitch, ShotPitch, elapsed / Rise)
            : Mathf.SmoothStep(ShotPitch, 0, (elapsed - Rise) / Return);
    }

    public void Blast(float scale)
    {
        if (!ShotFeedback.Shake || scale <= 0) return;
        strength = scale;
        blast = Time.time;
    }

    protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam,
        CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
    {
        if (stage != CinemachineCore.Stage.Finalize || !ShotFeedback.Shake) return;
        float age = Time.time - blast;
        float wave = strength * Mathf.Pow(Mathf.Clamp01(1 - age / .35f), 2);
        float pitch = PitchAt(Time.time);
        if (wave <= 0 && pitch <= 0) return;
        state.OrientationCorrection *= Quaternion.Euler(
            wave * Mathf.Sin(age * 78) - pitch,
            wave * Mathf.Sin(age * 61), .48f * wave * Mathf.Cos(age * 52));
    }
}
