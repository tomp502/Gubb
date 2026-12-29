#version 450

layout(location = 0) in vec4 colour;
layout(location = 1) in vec2 textureCoordinate;
layout(set = 0, binding = 0) uniform sampler2D groupImage;
layout(set = 1, binding = 0) uniform sampler2D coverageMask;
layout(location = 0) out vec4 outputColour;

void main() {
    float coverage = texture(coverageMask, textureCoordinate).r;
    outputColour = texture(groupImage, textureCoordinate) * colour.a * coverage;
}
