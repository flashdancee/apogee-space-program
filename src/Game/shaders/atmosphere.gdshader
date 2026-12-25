shader_type spatial;
render_mode blend_add, depth_draw_never, cull_front, unshaded;

uniform vec3 scatter_color : source_color = vec3(0.32, 0.62, 1.0);
uniform vec3 sunset_color : source_color = vec3(1.0, 0.45, 0.18);
uniform vec3 sun_direction = vec3(0.8, 0.3, 0.5);
uniform float intensity : hint_range(0.1, 4.0) = 1.65;
uniform float rim_power : hint_range(1.0, 8.0) = 3.2;

void fragment() {
    vec3 n = normalize(NORMAL);
    vec3 v = normalize(VIEW);
    vec3 world_n = normalize((INV_VIEW_MATRIX * vec4(n, 0.0)).xyz);
    vec3 sun_dir = normalize(sun_direction);

    // Back-face Fresnel halo around planetary limb
    float rim = pow(clamp(1.0 - abs(dot(n, v)), 0.0, 1.0), rim_power);
    float day = dot(-world_n, sun_dir);
    float day_factor = smoothstep(-0.25, 0.45, day);
    float terminator = exp(-pow((day - 0.05) * 4.5, 2.0));

    vec3 col = mix(scatter_color, sunset_color, terminator * 0.55);
    ALBEDO = col * intensity * (0.08 + 0.92 * day_factor);
    ALPHA = clamp(rim * (0.12 + 0.88 * day_factor), 0.0, 0.92);
}
