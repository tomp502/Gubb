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
layout(set = 0, binding = 0) uniform sampler2D glyphAtlas;
layout(location = 0) out vec4 outputColour;

const float linearGradientMode = 5.0;
const float radialGradientMode = 6.0;
const float roundedLinearGradientMode = 7.0;
const float roundedRadialGradientMode = 8.0;

float roundedDistance(vec2 point, vec2 halfSize, float radius) {
    vec2 q = abs(point) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

bool outsideEllipse(vec2 point, vec2 centre, vec2 radii) {
    if (radii.x <= 0.0 || radii.y <= 0.0) return false;
    vec2 normalised = (point - centre) / radii;
    return dot(normalised, normalised) > 1.0;
}

bool outsideRoundedClip(vec2 point) {
    vec4 bounds = rectangle.clipBounds;
    if (bounds.z < 0.0) return false;
    if (bounds.z <= 0.0 || bounds.w <= 0.0) return true;
    float right = bounds.x + bounds.z;
    float bottom = bounds.y + bounds.w;
    if (point.x < bounds.x || point.y < bounds.y || point.x >= right || point.y >= bottom) return true;
    vec2 tl = rectangle.clipTopRadii.xy;
    vec2 tr = rectangle.clipTopRadii.zw;
    vec2 br = rectangle.clipBottomRadii.xy;
    vec2 bl = rectangle.clipBottomRadii.zw;
    if (point.x < bounds.x + tl.x && point.y < bounds.y + tl.y &&
        outsideEllipse(point, vec2(bounds.x + tl.x, bounds.y + tl.y), tl)) return true;
    if (point.x >= right - tr.x && point.y < bounds.y + tr.y &&
        outsideEllipse(point, vec2(right - tr.x, bounds.y + tr.y), tr)) return true;
    if (point.x >= right - br.x && point.y >= bottom - br.y &&
        outsideEllipse(point, vec2(right - br.x, bottom - br.y), br)) return true;
    if (point.x < bounds.x + bl.x && point.y >= bottom - bl.y &&
        outsideEllipse(point, vec2(bounds.x + bl.x, bottom - bl.y), bl)) return true;
    return false;
}

vec3 decodeSrgb(float packed) {
    uint colour = uint(packed);
    return vec3((colour >> 16) & 255u, (colour >> 8) & 255u, colour & 255u);
}

vec4 sampleGradient(float position) {
    int stopCount = int(rectangle.viewport.w + 0.5);
    float firstOffset = rectangle.textureBounds[0];
    if (position <= firstOffset)
        return vec4(decodeSrgb(rectangle.colour[0]) / 255.0, 1.0);

    for (int index = 1; index < stopCount; index++) {
        float nextOffset = rectangle.textureBounds[index];
        if (position > nextOffset) continue;

        float previousOffset = rectangle.textureBounds[index - 1];
        float amount = clamp((position - previousOffset) / (nextOffset - previousOffset), 0.0, 1.0);
        vec3 previous = decodeSrgb(rectangle.colour[index - 1]);
        vec3 next = decodeSrgb(rectangle.colour[index]);
        vec3 channels = floor(mix(previous, next, amount) + vec3(0.5)) / 255.0;
        return vec4(channels, 1.0);
    }

    return vec4(decodeSrgb(rectangle.colour[stopCount - 1]) / 255.0, 1.0);
}

float roundedGradientCoverage(vec2 localPixel) {
    vec4 bounds = rectangle.clipBounds;
    float radius = rectangle.clipTopRadii.x;

    float pixelTop = floor(localPixel.y);
    float pixelLeft = floor(localPixel.x);
    bool straightRow = pixelTop >= bounds.y + radius && pixelTop + 1.0 <= bounds.y + bounds.w - radius;
    if (straightRow) return 1.0;

    float coverage = 0.0;
    for (int sampleIndex = 0; sampleIndex < 4; sampleIndex++) {
        float sampleY = pixelTop + float(sampleIndex) * 0.25 + 0.125;
        float edgeDistance = min(max(sampleY - bounds.y, 0.0), max(bounds.y + bounds.w - sampleY, 0.0));
        if (edgeDistance >= radius) {
            // A straight sample covers the snapped row even when neighbouring samples curve.
            coverage += 0.25;
            continue;
        }
        float horizontalInset = radius - sqrt(max(0.0, radius * radius - (radius - edgeDistance) * (radius - edgeDistance)));
        float left = bounds.x + horizontalInset;
        float right = bounds.x + bounds.z - horizontalInset;
        coverage += max(0.0, min(pixelLeft + 1.0, right) - max(pixelLeft, left)) * 0.25;
    }

    return clamp(coverage, 0.0, 1.0);
}

void main() {
    bool roundedGradient = textured > radialGradientMode + 0.5 && textured < roundedRadialGradientMode + 0.5;
    if (!roundedGradient && outsideRoundedClip(gl_FragCoord.xy)) discard;
    if (textured > linearGradientMode - 0.5 && textured < roundedRadialGradientMode + 0.5) {
        vec2 localPixel = localPosition + roundedShape.xy;
        vec2 fromCentre = localPixel - rectangle.bottomBorder.xy;
        bool radial = (textured > linearGradientMode + 0.5 && textured < radialGradientMode + 0.5) ||
            textured > roundedLinearGradientMode + 0.5;
        float position = radial
            ? length(fromCentre * rectangle.bottomBorder.zw)
            : 0.5 + dot(fromCentre, rectangle.bottomBorder.zw);
        float coverage = roundedGradient ? roundedGradientCoverage(localPixel) : 1.0;
        if (coverage <= 0.0) discard;
        outputColour = vec4(sampleGradient(position).rgb, coverage);
        return;
    }
    if (textured > 2.5) {
        outputColour = texture(glyphAtlas, textureCoordinate) * colour.a;
        return;
    }
    if (textured > 1.5) {
        vec2 halfSize = roundedShape.xy;
        float radius = min(roundedShape.z, min(halfSize.x, halfSize.y));
        float edge = min(roundedShape.w, min(halfSize.x, halfSize.y));
        float outer = clamp(0.5 - roundedDistance(localPosition, halfSize, radius), 0.0, 1.0);
        vec2 innerSize = halfSize - edge;
        float inner = min(innerSize.x, innerSize.y) <= 0.0 ? 0.0 :
            clamp(0.5 - roundedDistance(localPosition, innerSize, max(0.0, radius - edge)), 0.0, 1.0);
        float borderCoverage = edge > 0.0 ? max(0.0, outer - inner) : 0.0;
        float fillCoverage = (outer - borderCoverage) * colour.a;
        float coverage = borderCoverage + fillCoverage;
        // Equal-width corner colours meet on the diagonal between adjacent edges.
        bool bottomSector = localPosition.y >= 0.0 && halfSize.y - localPosition.y <= halfSize.x - abs(localPosition.x);
        vec3 edgeColour = bottomSector ? bottomBorderColour : borderColour;
        outputColour = vec4(coverage > 0.0 ? (edgeColour * borderCoverage + colour.rgb * fillCoverage) / coverage : vec3(0), coverage);
        return;
    }
    float coverage = textured > 0.5 ? texture(glyphAtlas, textureCoordinate).r : 1.0;
    outputColour = vec4(colour.rgb, colour.a * coverage);
}
