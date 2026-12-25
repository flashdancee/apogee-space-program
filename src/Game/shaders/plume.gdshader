shader_type spatial;
render_mode blend_add, depth_draw_never, cull_disabled, unshaded;

uniform float throttle : hint_range(0.0, 1.0) = 1.0;
uniform float vacuum_factor : hint_range(0.0, 1.0) = 0.0;
uniform vec3 core_color : source_color = vec3(1.0, 0.94, 0.72);
uniform vec3 outer_color : source_color = vec3(1.0, 0.42, 0.12);
uniform vec3 vac_color : source_color = vec3(0.45, 0.58, 1.0);

void vertex() {
    // Expand plume cone width dramatically in vacuum (authentic under-expanded rocket exhaust)
    float down = clamp(0.5 - VERTEX.y, 0.0, 1.0);
    float flare = 1.0 + down * (0.4 + 2.4 * vacuum_factor);
    VERTEX.x *= flare;
    VERTEX.z *= flare;

    // Subtle high-frequency combustion flicker
    float flicker = 1.0 + 0.06 * sin(TIME * 48.0 + VERTEX.y * 12.0);
    VERTEX.y *= (0.35 + 0.95 * throttle) * flicker;
}

void fragment() {
    float v = clamp(UV.y, 0.0, 1.0);
    // Mach diamond shock rings in dense atmosphere, fading out in vacuum
    float diamonds = (1.0 - vacuum_factor) * 0.32 * pow(max(0.0, cos(v * 22.0 - TIME * 18.0)), 4.0);
    vec3 edge_tint = mix(outer_color, vac_color, vacuum_factor * 0.75);
    vec3 col = mix(core_color, edge_tint, smoothstep(0.05, 0.85, v));
    col += core_color * diamonds;

    float fresnel = pow(abs(dot(NORMAL, VIEW)), 0.7);
    float fade_tip = smoothstep(1.0, 0.18, v);
    float alpha = clamp(throttle * fade_tip * (0.35 + 0.65 * fresnel) * (1.0 - 0.35 * vacuum_factor), 0.0, 0.95);

    ALBEDO = col * (1.8 + 0.8 * throttle);
    ALPHA = alpha;
}
