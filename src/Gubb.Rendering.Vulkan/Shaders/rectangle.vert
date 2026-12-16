#version 450

layout(push_constant) uniform Rectangle {
    vec4 bounds;
    vec4 colour;
    vec4 viewport;
    vec4 textureBounds;
    vec4 bottomBorder;
    vec4 clipBounds;
    vec4 clipTopRadii;
    vec4 clipBottomRadii;
} rectangle;

layout(location = 0) out vec4 colour;
layout(location = 1) out vec2 textureCoordinate;
layout(location = 2) flat out float textured;
layout(location = 3) out vec2 localPosition;
layout(location = 4) flat out vec4 roundedShape;
layout(location = 5) flat out vec3 borderColour;
layout(location = 6) flat out vec3 bottomBorderColour;

const vec2 corners[6] = vec2[6](
    vec2(0, 0), vec2(1, 0), vec2(0, 1),
    vec2(0, 1), vec2(1, 0), vec2(1, 1));

void main() {
    vec2 position = rectangle.bounds.xy + corners[gl_VertexIndex] * rectangle.bounds.zw;
    gl_Position = vec4(position * 2.0 / rectangle.viewport.xy - 1.0, 0, 1);
    colour = rectangle.colour;
    textureCoordinate = rectangle.textureBounds.xy + corners[gl_VertexIndex] * rectangle.textureBounds.zw;
    textured = rectangle.viewport.z;
    localPosition = (corners[gl_VertexIndex] - 0.5) * rectangle.bounds.zw;
    roundedShape = vec4(rectangle.bounds.zw * 0.5, rectangle.viewport.w, rectangle.textureBounds.w);
    borderColour = rectangle.textureBounds.xyz;
    bottomBorderColour = rectangle.bottomBorder.xyz;
}
