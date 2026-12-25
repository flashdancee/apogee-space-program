using Godot;

namespace Apogee.Game.Audio;

/// <summary>
/// Zero-asset procedural DSP spaceflight audio synthesizer using Godot AudioStreamGenerator.
/// Generates real-time rocket combustion roar (muffled smoothly in vacuum), jet turbine whine,
/// RCS cold-gas puffs, dynamic-pressure wind, reentry plasma crackle, staging pyrotechnics,
/// parachute canopy pop, and metallic orbital docking latch lock.
/// </summary>
public partial class FlightAudioEngine : Node
{
    private const float SampleRate = 22050.0f;

    private AudioStreamPlayer _player = null!;
    private AudioStreamGeneratorPlayback? _playback;

    // Live audio parameters driven each frame by FlightController
    public float RocketThrottle { get; set; }
    public float JetThrottle { get; set; }
    public float PressureAtm { get; set; } = 1.0f;
    public float RcsActivity { get; set; }
    public float DynamicPressureKpa { get; set; }
    public float ThermalFraction { get; set; }
    public bool Muted { get; set; }

    // DSP oscillator & filter state
    private float _subPhase;
    private float _jetPhase;
    private float _lpNoise;
    private float _lpRumble;
    private float _stagingEnv;
    private float _chuteEnv;
    private float _dockEnv;
    private float _dockPhase;
    private uint _rngState = 0x1234ABCD;

    public override void _Ready()
    {
        var generator = new AudioStreamGenerator
        {
            MixRate = SampleRate,
            BufferLength = 0.08f
        };

        _player = new AudioStreamPlayer
        {
            Name = "ProceduralSpaceAudio",
            Stream = generator,
            VolumeDb = -6.0f
        };
        AddChild(_player);

        // Headless dummy audio server handles Play() gracefully; guard playback handle
        _player.Play();
        _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
    }

    public void TriggerStagingThump() => _stagingEnv = 1.0f;
    public void TriggerParachutePop() => _chuteEnv = 1.0f;
    public void TriggerDockingClank() => _dockEnv = 1.0f;

    public override void _Process(double delta)
    {
        if (Muted || _playback is null)
            return;

        int framesAvailable = _playback.GetFramesAvailable();
        if (framesAvailable <= 0)
            return;

        // Cap per-frame push to avoid audio stall spikes
        int toFill = System.Math.Min(framesAvailable, 1024);
        float invSr = 1.0f / SampleRate;
        float atmoAir = Mathf.Clamp(PressureAtm, 0.0f, 1.0f);
        // In hard vacuum, rocket sound muffles down to hull-conducted low bass
        float lpCutoff = 0.045f + 0.24f * atmoAir;

        for (int i = 0; i < toFill; i++)
        {
            float white = NextWhiteNoise();

            // Filtered combustion brown/pink rumble
            _lpNoise += lpCutoff * (white - _lpNoise);
            _lpRumble += 0.018f * (white - _lpRumble);

            float sample = 0.0f;

            // 1. Rocket engine roar + 58 Hz sub-bass thrust thrum
            if (RocketThrottle > 0.01f)
            {
                _subPhase += (48.0f + 22.0f * RocketThrottle) * invSr;
                if (_subPhase >= 1.0f) _subPhase -= 1.0f;
                float sub = MathF.Sin(_subPhase * MathF.Tau);
                float rocketGain = RocketThrottle * (0.28f + 0.72f * atmoAir);
                sample += (_lpNoise * 0.52f + _lpRumble * 0.85f + sub * 0.24f) * rocketGain * 0.55f;
            }

            // 2. Air-breathing turbofan jet whine + exhaust
            if (JetThrottle > 0.01f && atmoAir > 0.02f)
            {
                _jetPhase += (320.0f + 680.0f * JetThrottle) * invSr;
                if (_jetPhase >= 1.0f) _jetPhase -= 1.0f;
                float whine = MathF.Sin(_jetPhase * MathF.Tau) * 0.14f;
                sample += (whine + _lpNoise * 0.35f) * JetThrottle * atmoAir * 0.45f;
            }

            // 3. RCS cold-gas high-frequency puff
            if (RcsActivity > 0.02f)
            {
                float hiss = white - _lpNoise;
                sample += hiss * RcsActivity * 0.22f;
            }

            // 4. Aerodynamic wind & hypersonic reentry plasma crackle
            if (DynamicPressureKpa > 1.0f)
            {
                float wind = Mathf.Clamp(DynamicPressureKpa / 40.0f, 0.0f, 1.0f);
                sample += _lpNoise * wind * 0.22f;
            }
            if (ThermalFraction > 0.28f)
            {
                float plasma = Mathf.Clamp((ThermalFraction - 0.28f) / 0.65f, 0.0f, 1.0f);
                float crackle = MathF.Abs(white) > 0.88f ? white * 0.6f : 0.0f;
                sample += (_lpNoise * 0.3f + crackle) * plasma * 0.45f;
            }

            // 5. One-shot staging pyrotechnic thump
            if (_stagingEnv > 0.002f)
            {
                float thump = MathF.Sin(_stagingEnv * 28.0f) * 0.65f + white * 0.45f;
                sample += thump * _stagingEnv * 0.75f;
                _stagingEnv *= 0.9991f;
            }

            // 6. Parachute canopy inflation snap
            if (_chuteEnv > 0.002f)
            {
                sample += (_lpNoise * 0.8f + white * 0.25f) * _chuteEnv * 0.6f;
                _chuteEnv *= 0.9993f;
            }

            // 7. Orbital docking metallic capture latch clank
            if (_dockEnv > 0.002f)
            {
                _dockPhase += 210.0f * invSr;
                if (_dockPhase >= 1.0f) _dockPhase -= 1.0f;
                float clank = (MathF.Sin(_dockPhase * MathF.Tau) + MathF.Sin(_dockPhase * 2.71f * MathF.Tau) * 0.5f) * 0.5f;
                sample += clank * _dockEnv * 0.65f;
                _dockEnv *= 0.9988f;
            }

            // Soft tanh limiter preventing harsh digital clipping
            float clamped = MathF.Tanh(sample);
            _playback.PushFrame(new Vector2(clamped, clamped));
        }
    }

    private float NextWhiteNoise()
    {
        // Fast xorshift32 deterministic noise
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x;
        return ((x & 0xFFFF) / 32768.0f) - 1.0f;
    }
}
