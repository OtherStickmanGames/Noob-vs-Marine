#ifndef LEGACY_BLOCK_ATLAS_INCLUDED
#define LEGACY_BLOCK_ATLAS_INCLUDED

static const float BLOCK_ATLAS_GRID = 16.0;

// Samples a 16x16 atlas tile repeatedly across greedy-merged quads using continuous hardware gradients
// computed prior to frac(), preserving original mip/anisotropic sharpness while preventing tile bleeding.
half4 SampleBlockAtlasTiled(TEXTURE2D_PARAM(atlasTex, atlasSampler), float2 localUv, float2 tileCoord)
{
    float tileUvSize = 1.0 / BLOCK_ATLAS_GRID;
    float2 uvDx = ddx(localUv) * tileUvSize;
    float2 uvDy = ddy(localUv) * tileUvSize;

    // Cap gradient to mip <= 3 (8x8 texels per tile on 1024 atlas) so DXT1 4x4 compression blocks never blend across adjacent tiles.
    float maxAllowedGrad = tileUvSize * 0.125;
    float maxGrad = max(max(abs(uvDx.x), abs(uvDx.y)), max(abs(uvDy.x), abs(uvDy.y)));
    float scale = min(1.0, maxAllowedGrad / max(maxGrad, 1e-8));
    uvDx *= scale;
    uvDy *= scale;

    float2 safeLocal = clamp(frac(localUv), 0.00015, 0.99985);
    float2 atlasUv = (tileCoord + safeLocal) * tileUvSize;

    return SAMPLE_TEXTURE2D_GRAD(atlasTex, atlasSampler, atlasUv, uvDx, uvDy);
}

#endif
