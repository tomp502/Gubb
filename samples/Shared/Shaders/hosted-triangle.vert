#version 450

layout(push_constant) uniform TriangleState {
    float phase;
    float aspect;
} state;

layout(location = 0) out vec3 colour;

void main() {
    const vec2 vertices[3] = vec2[3](
        vec2(-0.68, -0.58),
        vec2(0.68, -0.58),
        vec2(0.0, 0.72)
    );
    const vec3 colours[3] = vec3[3](
        vec3(0.15, 0.75, 1.0),
        vec3(1.0, 0.42, 0.16),
        vec3(0.48, 1.0, 0.35)
    );

    float pulse = 0.9 + 0.08 * sin(state.phase);
    float widthScale = clamp(1.5 / max(state.aspect, 0.001), 0.7, 1.2);
    vec2 position = vertices[gl_VertexIndex] * vec2(widthScale, pulse);
    gl_Position = vec4(position, 0.0, 1.0);
    colour = colours[gl_VertexIndex];
}
