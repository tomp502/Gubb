cbuffer Draw : register(b0)
{
    float4 bounds;
    float4 colour;
    float4 clipBounds;
    float4 roundedClipBounds;
    float4 clipTop;
    float4 clipBottom;
    float4 viewport;
    float4 shape;       // radius, border width, mode, unused
    float4 border;
    float4 borderBottom;
};

#ifdef DIRECT3D12
ByteAddressBuffer sourcePixels : register(t0);
float4 loadImage(float2 uv)
{
    uint2 size = uint2(viewport.zw);
    uint2 texel = min(uint2(uv * size), size - 1);
    uint packed = sourcePixels.Load((texel.y * size.x + texel.x) * 4);
    return float4(packed & 255, (packed >> 8) & 255, (packed >> 16) & 255, packed >> 24) / 255.0;
}
float loadCoverage(float2 uv)
{
    uint2 size = uint2(viewport.zw);
    uint2 texel = min(uint2(uv * size), size - 1);
    uint byteOffset = texel.y * size.x + texel.x;
    uint packed = sourcePixels.Load(byteOffset & ~3);
    return ((packed >> ((byteOffset & 3) * 8)) & 255) / 255.0;
}
#else
Texture2D sourceTexture : register(t0);
float4 loadImage(float2 uv)
{
    uint textureWidth, textureHeight;
    sourceTexture.GetDimensions(textureWidth, textureHeight);
    int2 texel = min(int2(uv * float2(textureWidth, textureHeight)), int2(textureWidth - 1, textureHeight - 1));
    return sourceTexture.Load(int3(texel, 0));
}
float loadCoverage(float2 uv)
{
    uint textureWidth, textureHeight;
    sourceTexture.GetDimensions(textureWidth, textureHeight);
    int2 texel = min(int2(uv * float2(textureWidth, textureHeight)), int2(textureWidth - 1, textureHeight - 1));
    return sourceTexture.Load(int3(texel, 0)).r;
}
#endif

struct VertexOutput
{
    float4 position : SV_Position;
    float2 local : TEXCOORD0;
    float2 uv : TEXCOORD1;
};

VertexOutput VS(uint vertexId : SV_VertexID)
{
    float2 uv;
    if (vertexId == 0 || vertexId == 3) uv = float2(0, 0);
    else if (vertexId == 1) uv = float2(1, 0);
    else if (vertexId == 2 || vertexId == 4) uv = float2(1, 1);
    else uv = float2(0, 1);

    VertexOutput output;
    float2 pixel = bounds.xy + uv * bounds.zw;
    output.position = float4(pixel.x / viewport.x * 2.0 - 1.0,
        1.0 - pixel.y / viewport.y * 2.0, 0, 1);
    output.local = uv * bounds.zw;
    output.uv = uv;
    return output;
}

float roundedDistance(float2 position, float2 halfSize, float radius)
{
    float2 q = abs(position) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

bool outsideEllipse(float2 position, float2 centre, float2 radii)
{
    if (radii.x <= 0 || radii.y <= 0) return false;
    float2 normalised = (position - centre) / radii;
    return dot(normalised, normalised) > 1.0;
}

bool outsideClip(float2 position)
{
    float2 size = roundedClipBounds.zw;
    if (size.x < 0 || size.y < 0) return false;
    if (size.x <= 0 || size.y <= 0 || position.x < roundedClipBounds.x || position.y < roundedClipBounds.y ||
        position.x >= roundedClipBounds.x + size.x || position.y >= roundedClipBounds.y + size.y) return true;
    float2 tl = clipTop.xy, tr = clipTop.zw, br = clipBottom.xy, bl = clipBottom.zw;
    if (position.x < roundedClipBounds.x + tl.x && position.y < roundedClipBounds.y + tl.y &&
        outsideEllipse(position, roundedClipBounds.xy + tl, tl)) return true;
    if (position.x >= roundedClipBounds.x + size.x - tr.x && position.y < roundedClipBounds.y + tr.y &&
        outsideEllipse(position, float2(roundedClipBounds.x + size.x - tr.x, roundedClipBounds.y + tr.y), tr)) return true;
    if (position.x >= roundedClipBounds.x + size.x - br.x && position.y >= roundedClipBounds.y + size.y - br.y &&
        outsideEllipse(position, roundedClipBounds.xy + size - br, br)) return true;
    if (position.x < roundedClipBounds.x + bl.x && position.y >= roundedClipBounds.y + size.y - bl.y &&
        outsideEllipse(position, float2(roundedClipBounds.x + bl.x, roundedClipBounds.y + size.y - bl.y), bl)) return true;
    return false;
}

float4 PS(VertexOutput input) : SV_Target
{
    float2 pixel = input.position.xy;
    if (pixel.x < clipBounds.x || pixel.y < clipBounds.y ||
        pixel.x >= clipBounds.x + clipBounds.z || pixel.y >= clipBounds.y + clipBounds.w || outsideClip(pixel)) discard;

    if (shape.z > 1.5)
        return loadImage(input.uv);
    if (shape.z > 0.5)
    {
        float coverage = loadCoverage(input.uv);
        return float4(colour.rgb, colour.a * coverage);
    }

    float2 halfSize = bounds.zw * 0.5;
    float2 local = input.local - halfSize;
    float radius = min(shape.x, min(halfSize.x, halfSize.y));
    float edge = min(shape.y, min(halfSize.x, halfSize.y));
    float outer = saturate(0.5 - roundedDistance(local, halfSize, radius));
    float2 innerSize = halfSize - edge;
    float inner = min(innerSize.x, innerSize.y) <= 0 ? 0 :
        saturate(0.5 - roundedDistance(local, innerSize, max(0, radius - edge)));
    bool bottomSector = local.y >= 0 && halfSize.y - local.y <= halfSize.x - abs(local.x);
    bool hasBorder = bottomSector ? borderBottom.a > 0 : border.a > 0;
    float borderCoverage = edge > 0 && hasBorder ? max(0, outer - inner) : 0;
    float fillCoverage = (outer - borderCoverage) * colour.a;
    float coverage = borderCoverage + fillCoverage;
    float3 edgeColour = bottomSector && borderBottom.a > 0 ? borderBottom.rgb : border.rgb;
    float3 rgb = coverage > 0 ? (edgeColour * borderCoverage + colour.rgb * fillCoverage) / coverage : 0;
    return float4(rgb, coverage);
}
