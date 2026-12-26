shader_type spatial;
render_mode blend_add, unshaded, cull_disabled, depth_draw_never;

uniform float intensity : hint_range(0.0, 1.0) = 0.0;
uniform vec3 velocity_dir_local = vec3(0.0, -1.0, 0.0);

void fragment() {
    // Firefly-style directional hypersonic reentry bow-shock plasma envelope
    vec3 n = normalize(NORMAL);
    float front = clamp(dot(n, normalize(velocity_dir_local)) * 0.85 + 0.25, 0.0, 1.0);
    float fresnel = pow(1.0 - abs(dot(n, normalize(VIEW))), 1.7);
    float flicker = 0.86 + 0.14 * sin(TIME * 38.0 + VERTEX.y * 9.0 + VERTEX.x * 7.0);

    vec3 coreCol = vec3(1.0, 0.92, 0.72);
    vec3 plasmaCol = vec3(1.0, 0.38, 0.08);
    vec3 trailCol = vec3(0.85, 0.14, 0.22);

    vec3 col = mix(trailCol, mix(plasmaCol, coreCol, pow(front, 2.0)), front);
    float a = intensity * (0.35 * front + 0.65 * fresnel * front) * flicker;
    ALBEDO = col;
    ALPHA = clamp(a, 0.0, 0.92);
}
