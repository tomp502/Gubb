#version 450

layout(location = 0) in vec4 glyphBounds;
layout(location = 1) in vec4 glyphTextureBounds;
layout(location = 2) in vec4 glyphColour;
layout(location = 3) in vec4 glyphViewport;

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
    vec2 corner = corners[gl_VertexIndex];
    vec2 position = glyphBounds.xy + corner * glyphBounds.zw;
    gl_Position = vec4(position * 2.0 / glyphViewport.xy - 1.0, 0, 1);
    colour = glyphColour;
    textureCoordinate = glyphTextureBounds.xy + corner * glyphTextureBounds.zw;
    textured = 1.0;
    localPosition = vec2(0);
    roundedShape = vec4(0);
    borderColour = vec3(0);
    bottomBorderColour = vec3(0);
}
