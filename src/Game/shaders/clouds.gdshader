shader_type spatial;
render_mode blend_mix, cull_back, depth_draw_opaque;

uniform vec3 sun_direction = vec3(0.7, 0.35, 0.6);
uniform float time_offset = 0.0;
uniform float cloud_opacity = 0.58;

float hash3(vec3 p) {
    p = fract(p * 0.3183099 + vec3(0.1, 0.2, 0.3));
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise3(vec3 x) {
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(mix(hash3(i + vec3(0,0,0)), hash3(i + vec3(1,0,0)), f.x),
            mix(hash3(i + vec3(0,1,0)), hash3(i + vec3(1,1,0)), f.x), f.y),
        mix(mix(hash3(i + vec3(0,0,1)), hash3(i + vec3(1,0,1)), f.x),
            mix(hash3(i + vec3(0,1,1)), hash3(i + vec3(1,1,1)), f.x), f.y),
        f.z);
}

float fbm(vec3 p) {
    float v = 0.0;
    float a = 0.52;
    for (int i = 0; i < 4; i++) {
        v += a * noise3(p);
        p = p * 2.08 + vec3(1.3, 0.7, -0.9);
        a *= 0.5;
    }
    return v;
}

varying vec3 v_local_dir;

void vertex() {
    v_local_dir = normalize(VERTEX);
}

void fragment() {
    // EVE-style drifting volumetric-look multi-band cloud cover
    vec3 p = v_local_dir * 4.5 + vec3(time_offset * 0.015, 0.0, -time_offset * 0.008);
    float n = fbm(p);
    float wisps = smoothstep(0.46, 0.76, n);

    float ndotl = dot(normalize(NORMAL), normalize(sun_direction));
    float day = smoothstep(-0.18, 0.28, ndotl);
    vec3 sunsetTint = mix(vec3(1.0, 0.52, 0.26), vec3(0.97, 0.98, 1.0), smoothstep(-0.05, 0.35, ndotl));
    ALBEDO = sunsetTint * (0.08 + 0.92 * day);
    EMISSION = sunsetTint * (0.05 * day);
    ALPHA = wisps * cloud_opacity * (0.18 + 0.82 * day);
}
