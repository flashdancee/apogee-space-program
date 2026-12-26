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
    public bool ChattererEnabled { get; set; } = true;
    public bool IsCrewedVessel { get; set; } = true;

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

    // Chatterer procedural radio state (NASA 2525 Hz / 2475 Hz Quindar tones + formant speech + probe beeps)
    private float _chatterCooldown = 6.0f;
    private float _chatterTimeLeft;
    private float _chatterTotalDur;
    private float _chatterTonePhase;
    private float _chatterVoicePhase;
    private float _chatterFormantPhase;
    private float _chatterSyllableTimer;
    private float _chatterPitchHz = 180.0f;
    private bool _chatterIsProbeBeep;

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

    public void TriggerChatterBurst(bool forceProbeBeep = false)
    {
        if (!ChattererEnabled) return;
        _chatterIsProbeBeep = forceProbeBeep || !IsCrewedVessel;
        _chatterTotalDur = _chatterIsProbeBeep ? 0.95f : (1.5f + MathF.Abs(NextWhiteNoise()) * 1.4f);
        _chatterTimeLeft = _chatterTotalDur;
        _chatterPitchHz = 145.0f + MathF.Abs(NextWhiteNoise()) * 95.0f;
        _chatterCooldown = 14.0f + MathF.Abs(NextWhiteNoise()) * 14.0f;
    }

    public override void _Process(double delta)
    {
        if (Muted || _playback is null)
            return;

        if (ChattererEnabled && _chatterTimeLeft <= 0.0f)
        {
            _chatterCooldown -= (float)delta;
            if (_chatterCooldown <= 0.0f)
                TriggerChatterBurst();
        }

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

            // 8. Chatterer mod: NASA Quindar tones (2525 / 2475 Hz), formant radio speech, & Sputnik probe pings
            if (ChattererEnabled && _chatterTimeLeft > 0.0f)
            {
                float elapsed = _chatterTotalDur - _chatterTimeLeft;
                _chatterTimeLeft -= invSr;

                if (_chatterIsProbeBeep)
                {
                    // Classic dual-pulse satellite telemetry ping
                    bool pulse = (elapsed < 0.14f) || (elapsed > 0.24f && elapsed < 0.38f) || (elapsed > 0.52f && elapsed < 0.62f);
                    if (pulse)
                    {
                        float freq = elapsed > 0.45f ? 1480.0f : 1120.0f;
                        _chatterTonePhase += freq * invSr;
                        if (_chatterTonePhase >= 1.0f) _chatterTonePhase -= 1.0f;
                        sample += MathF.Sin(_chatterTonePhase * MathF.Tau) * 0.11f;
                    }
                }
                else
                {
                    if (elapsed < 0.12f)
                    {
                        // Quindar intro beep (2525 Hz)
                        _chatterTonePhase += 2525.0f * invSr;
                        if (_chatterTonePhase >= 1.0f) _chatterTonePhase -= 1.0f;
                        sample += MathF.Sin(_chatterTonePhase * MathF.Tau) * 0.10f;
                    }
                    else if (_chatterTimeLeft < 0.12f)
                    {
                        // Quindar outro beep (2475 Hz)
                        _chatterTonePhase += 2475.0f * invSr;
                        if (_chatterTonePhase >= 1.0f) _chatterTonePhase -= 1.0f;
                        sample += MathF.Sin(_chatterTonePhase * MathF.Tau) * 0.10f;
                    }
                    else
                    {
                        // Garbled VHF radio syllable cadence + gentle static squelch
                        _chatterSyllableTimer -= invSr;
                        if (_chatterSyllableTimer <= 0.0f)
                        {
                            _chatterSyllableTimer = 0.07f + MathF.Abs(NextWhiteNoise()) * 0.09f;
                            _chatterPitchHz = 135.0f + MathF.Abs(NextWhiteNoise()) * 130.0f;
                        }
                        _chatterVoicePhase += _chatterPitchHz * invSr;
                        if (_chatterVoicePhase >= 1.0f) _chatterVoicePhase -= 1.0f;
                        _chatterFormantPhase += (_chatterPitchHz * 3.8f) * invSr;
                        if (_chatterFormantPhase >= 1.0f) _chatterFormantPhase -= 1.0f;

                        float env = MathF.Sin(elapsed * 22.0f) > -0.25f ? 1.0f : 0.15f;
                        float voice = MathF.Tanh(MathF.Sin(_chatterVoicePhase * MathF.Tau) * 1.8f) * MathF.Sin(_chatterFormantPhase * MathF.Tau);
                        float radioStatic = (white - _lpNoise) * 0.045f;
                        sample += (voice * 0.085f * env + radioStatic);
                    }
                }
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
