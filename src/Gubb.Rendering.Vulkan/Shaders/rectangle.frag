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

void main() {
    if (outsideRoundedClip(gl_FragCoord.xy)) discard;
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
