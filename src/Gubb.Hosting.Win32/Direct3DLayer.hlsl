cbuffer LayerPass : register(b0)
{
    float4 layerBounds;
    float4 layerClip;
    float4 layerRoundedClip;
    float4 layerClipTop;
    float4 layerClipBottom;
    float4 layerViewport;
    float4 layerEffect;
    float4 layerMirrorBounds;
};

Texture2D layerSource : register(t0);
Texture2D layerOriginal : register(t1);
Texture2D layerBackdrop : register(t2);
#ifdef DIRECT3D12
ByteAddressBuffer layerCoverage : register(t3);
#else
Texture2D layerCoverage : register(t3);
#endif

struct LayerVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

LayerVertexOutput VSLayer(uint vertexId : SV_VertexID)
{
    float2 corner;
    if (vertexId == 0 || vertexId == 3) corner = float2(0, 0);
    else if (vertexId == 1) corner = float2(1, 0);
    else if (vertexId == 2 || vertexId == 4) corner = float2(1, 1);
    else corner = float2(0, 1);

    float2 boundsEnd = layerBounds.xy + layerBounds.zw;
    float2 visibleStart = max(min(layerBounds.xy, boundsEnd), layerClip.xy);
    float2 visibleEnd = min(max(layerBounds.xy, boundsEnd), layerClip.xy + layerClip.zw);
    LayerVertexOutput output;
    if (any(visibleEnd <= visibleStart) || any(layerBounds.zw == 0))
    {
        output.position = float4(-2, -2, 0, 1);
        output.uv = 0;
        return output;
    }

    float2 uvStart = (visibleStart - layerBounds.xy) / layerBounds.zw;
    float2 uvEnd = (visibleEnd - layerBounds.xy) / layerBounds.zw;
    float2 pixel = lerp(visibleStart, visibleEnd, corner);
    output.position = float4(pixel.x / layerViewport.x * 2.0 - 1.0,
        1.0 - pixel.y / layerViewport.y * 2.0, 0, 1);
    output.uv = lerp(uvStart, uvEnd, corner);
    return output;
}

bool layerOutsideEllipse(float2 position, float2 centre, float2 radii)
{
    if (radii.x <= 0 || radii.y <= 0) return false;
    float2 normalised = (position - centre) / radii;
    return dot(normalised, normalised) > 1.0;
}

bool layerOutsideRoundedClip(float2 position)
{
    float2 size = layerRoundedClip.zw;
    if (size.x < 0 || size.y < 0) return false;
    if (size.x <= 0 || size.y <= 0 || position.x < layerRoundedClip.x || position.y < layerRoundedClip.y ||
        position.x >= layerRoundedClip.x + size.x || position.y >= layerRoundedClip.y + size.y) return true;
    float2 tl = layerClipTop.xy, tr = layerClipTop.zw, br = layerClipBottom.xy, bl = layerClipBottom.zw;
    if (position.x < layerRoundedClip.x + tl.x && position.y < layerRoundedClip.y + tl.y &&
        layerOutsideEllipse(position, layerRoundedClip.xy + tl, tl)) return true;
    if (position.x >= layerRoundedClip.x + size.x - tr.x && position.y < layerRoundedClip.y + tr.y &&
        layerOutsideEllipse(position, float2(layerRoundedClip.x + size.x - tr.x, layerRoundedClip.y + tr.y), tr)) return true;
    if (position.x >= layerRoundedClip.x + size.x - br.x && position.y >= layerRoundedClip.y + size.y - br.y &&
        layerOutsideEllipse(position, layerRoundedClip.xy + size - br, br)) return true;
    if (position.x < layerRoundedClip.x + bl.x && position.y >= layerRoundedClip.y + size.y - bl.y &&
        layerOutsideEllipse(position, float2(layerRoundedClip.x + bl.x, layerRoundedClip.y + size.y - bl.y), bl)) return true;
    return false;
}

float4 layerClampedSample(float2 samplePosition)
{
    float2 maximum = layerViewport.zw - 1.0;
    samplePosition = clamp(samplePosition, 0.0, maximum);
    int2 lower = int2(floor(samplePosition));
    int2 upper = min(lower + 1, int2(maximum));
    float2 fraction = samplePosition - lower;
    float4 a = layerSource.Load(int3(lower, 0));
    float4 b = layerSource.Load(int3(upper.x, lower.y, 0));
    float4 c = layerSource.Load(int3(lower.x, upper.y, 0));
    float4 d = layerSource.Load(int3(upper, 0));
    return lerp(lerp(a, b, fraction.x), lerp(c, d, fraction.x), fraction.y);
}

float4 layerOriginalSample(float2 samplePosition)
{
    float2 maximum = layerViewport.zw - 1.0;
    samplePosition = clamp(samplePosition, 0.0, maximum);
    int2 lower = int2(floor(samplePosition));
    int2 upper = min(lower + 1, int2(maximum));
    float2 fraction = samplePosition - lower;
    float4 a = layerOriginal.Load(int3(lower, 0));
    float4 b = layerOriginal.Load(int3(upper.x, lower.y, 0));
    float4 c = layerOriginal.Load(int3(lower.x, upper.y, 0));
    float4 d = layerOriginal.Load(int3(upper, 0));
    return lerp(lerp(a, b, fraction.x), lerp(c, d, fraction.x), fraction.y);
}

float4 layerBackdropSample(float2 samplePosition)
{
    float2 maximum = layerViewport.zw - 1.0;
    samplePosition = clamp(samplePosition, 0.0, maximum);
    int2 lower = int2(floor(samplePosition));
    int2 upper = min(lower + 1, int2(maximum));
    float2 fraction = samplePosition - lower;
    float4 a = layerBackdrop.Load(int3(lower, 0));
    float4 b = layerBackdrop.Load(int3(upper.x, lower.y, 0));
    float4 c = layerBackdrop.Load(int3(lower.x, upper.y, 0));
    float4 d = layerBackdrop.Load(int3(upper, 0));
    return lerp(lerp(a, b, fraction.x), lerp(c, d, fraction.x), fraction.y);
}

float4 layerTransparentSample(float2 samplePosition)
{
    float2 size = layerViewport.zw;
    int2 lower = int2(floor(samplePosition));
    float2 fraction = samplePosition - lower;
    int2 upper = lower + 1;
    float4 a = all(lower >= 0) && all(lower < size) ? layerSource.Load(int3(lower, 0)) : 0;
    float4 b = upper.x >= 0 && upper.x < size.x && lower.y >= 0 && lower.y < size.y
        ? layerSource.Load(int3(upper.x, lower.y, 0)) : 0;
    float4 c = lower.x >= 0 && lower.x < size.x && upper.y >= 0 && upper.y < size.y
        ? layerSource.Load(int3(lower.x, upper.y, 0)) : 0;
    float4 d = all(upper >= 0) && all(upper < size) ? layerSource.Load(int3(upper, 0)) : 0;
    return lerp(lerp(a, b, fraction.x), lerp(c, d, fraction.x), fraction.y);
}

float layerMirrorCoordinate(float sampleCoordinate, float start, float extent)
{
    if (extent <= 1.0) return start;
    float last = extent - 1.0;
    float period = 2.0 * last;
    float local = fmod(sampleCoordinate - start, period);
    if (local < 0) local += period;
    return start + (local <= last ? local : period - local);
}

float4 layerBlurSample(float2 samplePosition)
{
    if (layerEffect.w > 0.5)
    {
        samplePosition.x = layerMirrorCoordinate(samplePosition.x, layerMirrorBounds.x, layerMirrorBounds.z);
        samplePosition.y = layerMirrorCoordinate(samplePosition.y, layerMirrorBounds.y, layerMirrorBounds.w);
    }
    return layerTransparentSample(samplePosition);
}

float4 PSLayer(LayerVertexOutput input) : SV_Target
{
    float2 pixel = input.position.xy;
    if (pixel.x < layerClip.x || pixel.y < layerClip.y ||
        pixel.x >= layerClip.x + layerClip.z || pixel.y >= layerClip.y + layerClip.w ||
        layerOutsideRoundedClip(pixel)) discard;

    if (layerEffect.x == 3)
    {
        float4 original = layerOriginalSample(input.uv * layerViewport.zw - 0.5);
        float4 backdrop = layerBackdropSample(input.uv * layerViewport.zw - 0.5);
        float4 foreground = layerClampedSample(input.uv * layerViewport.zw - 0.5);
        float4 group = foreground + backdrop * (1.0 - foreground.a);
        return lerp(original, group, saturate(layerEffect.y));
    }

    if (layerEffect.x == 0)
    {
        float4 foreground = layerClampedSample(input.uv * layerViewport.zw - 0.5);
        if (layerEffect.z > 0.5)
        {
            uint2 size = uint2(layerViewport.zw);
            uint2 texel = min(uint2(input.uv * size), size - 1);
#ifdef DIRECT3D12
            uint byteOffset = texel.y * size.x + texel.x;
            uint packed = layerCoverage.Load(byteOffset & ~3);
            float coverage = ((packed >> ((byteOffset & 3) * 8)) & 255) / 255.0;
#else
            float coverage = layerCoverage.Load(int3(texel, 0)).r;
#endif
            foreground *= coverage;
        }
        return foreground * saturate(layerEffect.y);
    }

    float2 centre = input.uv * layerViewport.zw - 0.5;
    float sigma = min(max(layerEffect.z, 0.0), 1.0e20);
    if (sigma <= 0.0) return layerBlurSample(centre);
    float support = min(3.0 * sigma, 3.0e20);
    int radius = min((int)ceil(min(support, 49.0)), 48);
    float spacing = support / radius;
    float2 axis = layerEffect.x == 1 ? float2(1, 0) : float2(0, 1);
    float4 sum = 0;
    float total = 0;
    for (int offset = -radius; offset <= radius; offset++)
    {
        float distance = offset * spacing;
        float normalisedDistance = distance / sigma;
        float weight = exp(-0.5 * normalisedDistance * normalisedDistance);
        sum += layerBlurSample(centre + axis * distance) * weight;
        total += weight;
    }
    return sum / total;
}
