#version 450

layout(location = 0) in vec4 colour;
layout(location = 1) in vec2 textureCoordinate;
layout(location = 2) flat in float textured;
layout(location = 3) in vec2 localPosition;
layout(location = 4) flat in vec4 roundedShape;
layout(location = 5) flat in vec3 borderColour;
layout(location = 6) flat in vec3 bottomBorderColour;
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
layout(set = 0, binding = 0) uniform sampler2D sourceImage;
layout(location = 0) out vec4 outputColour;

vec4 transparentSample(vec2 point, ivec2 size) {
    if (any(lessThan(point, vec2(-1.0))) || any(greaterThanEqual(point, vec2(size)))) return vec4(0.0);
    ivec2 lower = ivec2(floor(point));
    vec2 fraction = point - vec2(lower);
    ivec2 upper = lower + ivec2(1);
    vec4 a = all(greaterThanEqual(lower, ivec2(0))) && all(lessThan(lower, size))
        ? texelFetch(sourceImage, lower, 0) : vec4(0.0);
    vec4 b = upper.x >= 0 && upper.x < size.x && lower.y >= 0 && lower.y < size.y
        ? texelFetch(sourceImage, ivec2(upper.x, lower.y), 0) : vec4(0.0);
    vec4 c = lower.x >= 0 && lower.x < size.x && upper.y >= 0 && upper.y < size.y
        ? texelFetch(sourceImage, ivec2(lower.x, upper.y), 0) : vec4(0.0);
    vec4 d = all(greaterThanEqual(upper, ivec2(0))) && all(lessThan(upper, size))
        ? texelFetch(sourceImage, upper, 0) : vec4(0.0);
    return mix(mix(a, b, fraction.x), mix(c, d, fraction.x), fraction.y);
}

float mirrorCoordinate(float point, float start, float extent) {
    if (extent <= 1.0) return start;
    float last = extent - 1.0;
    float period = 2.0 * last;
    float local = mod(point - start, period);
    return start + (local <= last ? local : period - local);
}

vec4 sampleSource(vec2 point, ivec2 size) {
    if (rectangle.colour.z > 0.5) {
        point = vec2(mirrorCoordinate(point.x, rectangle.bottomBorder.x, rectangle.bottomBorder.z),
            mirrorCoordinate(point.y, rectangle.bottomBorder.y, rectangle.bottomBorder.w));
    }
    return transparentSample(point, size);
}

void main() {
    ivec2 size = textureSize(sourceImage, 0);
    vec2 centre = textureCoordinate * vec2(size) - 0.5;
    float sigma = min(max(rectangle.colour.x, 0.0), 1.0e20);
    if (sigma <= 0.0) {
        outputColour = sampleSource(centre, size);
        return;
    }

    float support = min(3.0 * sigma, 3.0e20);
    int radius = min(int(ceil(min(support, 49.0))), 48);
    float sampleSpacing = support / float(radius);
    vec2 axis = rectangle.colour.y > 0.5 ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
    vec4 sum = vec4(0.0);
    float total = 0.0;
    for (int offset = -radius; offset <= radius; offset++) {
        float distance = float(offset) * sampleSpacing;
        float normalisedDistance = distance / sigma;
        float weight = exp(-0.5 * normalisedDistance * normalisedDistance);
        sum += sampleSource(centre + axis * distance, size) * weight;
        total += weight;
    }
    outputColour = sum / total;
}
