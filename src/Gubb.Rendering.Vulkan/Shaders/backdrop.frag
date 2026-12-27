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
layout(set = 0, binding = 0) uniform sampler2D originalParent;
layout(set = 0, binding = 1) uniform sampler2D blurredParent;
layout(set = 0, binding = 2) uniform sampler2D foreground;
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
    vec4 original = texture(originalParent, textureCoordinate);
    vec4 backdrop = texture(blurredParent, textureCoordinate);
    vec4 front = texture(foreground, textureCoordinate);
    vec4 group = front + backdrop * (1.0 - front.a);
    outputColour = mix(original, group, clamp(rectangle.colour.x, 0.0, 1.0));
}
