#ifndef LUCENT_PATH_REUSE_CONTINUATION_INCLUDED
#define LUCENT_PATH_REUSE_CONTINUATION_INCLUDED

#include "Assets/LucentPath/Shaders/LucentPathSurfaceHit.hlsl"
#include "SpatialHashGrid.hlsl"

struct PathReuseScratch
{
    uint cellKey;
    uint cellIndex;
    uint prefixXY;
    uint prefixZMode;
    uint predictionXY;
    uint predictionZ;
};

struct PathReuseCell
{
    uint key;
    uint count;
    uint lastTrace;
    uint meanXY;
    uint meanZError;
    uint ticket;
};

#if defined(LUCENT_PATH_REUSE_COMPACT)
RWStructuredBuffer<uint> _ActivePathIndices;
RWStructuredBuffer<uint> _DispatchArgs;
StructuredBuffer<PathReuseCell> _PathReuseCells;
#else
RWStructuredBuffer<PathReuseCell> _PathReuseCells;
#endif

int _PathReusePairDistance;
int _CurrentSampleIndex;

RWStructuredBuffer<PathReuseScratch> _PathReuseScratch;
RWStructuredBuffer<uint> _PathFlags;
StructuredBuffer<GpuStoredHit> _HitGBuffer;
RWTexture2D<float4> _PathReuseSurfaceSum;

static const uint PathReuseTrain = 1u;
static const uint PathReuseCorrect = 2u;
static const uint PathReuseSkip = 3u;
static const uint PathReuseCorrectSparse = 4u;
static const uint PathReuseMinTraces = 4u;
static const uint PathReuseMaxAge = 24u;
static const uint PathReuseEmptyTicket = 0xffffffffu;
static const uint PathReuseTicketStride = 0x9e3779b1u;
static const uint PathReuseTicketInverse = 0x0e8b2f51u;
static const uint PathReuseCellCount = 65536u;
static const float PathReuseCellSize = 0.25;

uint PathReuseIndex(uint2 pixel)
{
    return pixel.y * (uint)_Width + pixel.x;
}

uint PathReusePack(float2 values)
{
    uint2 packed = f32tof16(values);
    return packed.x | (packed.y << 16u);
}

float2 PathReuseUnpack(uint packed)
{
    return f16tof32(uint2(packed & 0xffffu, packed >> 16u));
}

float PathReuseMaxComponent(float3 value)
{
    return max(value.x, max(value.y, value.z));
}

void PathReusePair(uint2 dispatchPixel, out uint2 a, out uint2 b)
{
    uint step = (uint)_PathReusePairDistance;
    bool vertical = ((uint)_CurrentSampleIndex & 2u) != 0u;
    uint coordinate = vertical ? dispatchPixel.y : dispatchPixel.x;
    uint2 offset = vertical ? uint2(0, step) : uint2(step, 0);
    a = dispatchPixel + (coordinate / step) * offset;
    b = a + offset;
}

uint2 PathReuseCellAddress(GpuStoredHit hit)
{
    float3 normal = _LucentUnpackOct32(hit.packedNormalsRoughAnisoTangent.z);
    uint3 normalBin = (uint3)round(saturate(normal * 0.5 + 0.5) * 8.0);
    uint packedNormal = normalBin.x | (normalBin.y << 4u) | (normalBin.z << 8u);
    uint surfaceKey = SpatialHashCell(uint3(StoredHitInstanceId(hit), StoredHitMaterialIndex(hit), packedNormal), 0x7d2ab1e5u);
    uint3 cell = asuint(SpatialHashCellCoord(hit.positionPacked.xyz, PathReuseCellSize));
    uint hash = SpatialHashCell(cell, surfaceKey);
    return uint2(hash & (PathReuseCellCount - 1u), SpatialHashPcg(hash ^ 0x4ea12cd3u));
}

uint PathReuseTicketSeed()
{
    return SpatialHashPcg((uint)_CurrentSampleIndex ^ 0xb335ca21u);
}

#if defined(LUCENT_PATH_REUSE_COMPACT)
bool PathReuseBegin(uint2 pixel, uint index, GpuStoredHit hit, uint draw)
{
    float3 prefix = _PathReuseSurfaceSum[pixel].rgb;
    float3 predicted = 0.0;
    uint mode = all(isfinite(prefix)) ? PathReuseTrain : 0u;

    uint2 cellAddress = PathReuseCellAddress(hit);
    PathReuseCell history = _PathReuseCells[cellAddress.x];
    uint age = (uint)_CurrentSampleIndex - history.lastTrace;
    if (mode != 0u && history.key == cellAddress.y && history.count >= PathReuseMinTraces &&
        age > 0u && age <= PathReuseMaxAge)
    {
        float2 tail = PathReuseUnpack(history.meanZError);
        float3 prediction = float3(PathReuseUnpack(history.meanXY), tail.x);
        predicted = min(prediction, max(prefix, 0.0));
        float scale = max(PathReuseMaxComponent(prefix + prediction), 0.5);
        if (PathReuseMaxComponent(prediction - predicted) <= 0.75 * scale && tail.y <= 1.5 * scale)
        {
            float3 sparsePrediction = min(prediction, max(prefix, 0.0) * 0.6);
            bool stable = history.count >= 8u && tail.y <= 0.5 * scale &&
                PathReuseMaxComponent(prediction - sparsePrediction) <= 0.45 * scale;
            if (stable)
                predicted = sparsePrediction;
            bool traceFresh = draw < (stable ? 3u : 4u);
            mode = traceFresh ? (stable ? PathReuseCorrectSparse : PathReuseCorrect) : PathReuseSkip;
        }
    }

    PathReuseScratch scratch;
    scratch.cellKey = cellAddress.y;
    scratch.cellIndex = cellAddress.x;
    scratch.prefixXY = PathReusePack(prefix.xy);
    scratch.prefixZMode = f32tof16(prefix.z) | (mode << 16u);
    uint3 predictionBits = f32tof16(predicted);
    predictionBits -= (uint3)(f16tof32(predictionBits) > predicted);
    scratch.predictionXY = predictionBits.x | (predictionBits.y << 16u);
    scratch.predictionZ = predictionBits.z;
    _PathReuseScratch[index] = scratch;

    if (mode == PathReuseSkip)
        _PathFlags[index] &= ~PATH_FLAG_ACTIVE;
    return mode != PathReuseSkip;
}

void PathReuseAppendRays(uint indexA, uint indexB, bool liveA, bool liveB)
{
    uint count = (uint)liveA + (uint)liveB;
    uint waveCount = WaveActiveSum(count);
    uint firstSlot = 0u;
    if (WaveIsFirstLane() && waveCount != 0u)
        InterlockedAdd(_DispatchArgs[0], waveCount, firstSlot);

    uint slot = WaveReadLaneFirst(firstSlot) + WavePrefixSum(count);
    if (liveA)
        _ActivePathIndices[slot] = indexA;
    if (liveB)
        _ActivePathIndices[slot + (uint)liveA] = indexB;
}

[numthreads(8, 8, 1)]
void CSCompactPathReuseContinuations(uint3 id : SV_DispatchThreadID)
{
    uint2 a, b;
    PathReusePair(id.xy, a, b);
    if (any(a >= uint2(_Width, _Height)))
        return;

    uint indexA = PathReuseIndex(a);
    uint indexB = PathReuseIndex(b);
    uint flagsA = _PathFlags[indexA];
    bool hasPartner = all(b < uint2(_Width, _Height));
    uint flagsB = 0u;
    if (hasPartner)
        flagsB = _PathFlags[indexB];
    bool liveA = (flagsA & PATH_FLAG_ACTIVE) != 0u;
    bool liveB = (flagsB & PATH_FLAG_ACTIVE) != 0u;
    const uint eligible = PATH_FLAG_ACTIVE | PATH_FLAG_REUSE_DIFFUSE;
    if (hasPartner && ((flagsA & eligible) == eligible || (flagsB & eligible) == eligible))
    {
        uint draw = SpatialHashCell(uint3(a, (uint)_CurrentSampleIndex), 0x9ab123b7u) & 7u;
        if ((flagsA & eligible) == eligible)
            liveA = PathReuseBegin(a, indexA, _HitGBuffer[indexA], draw);
        if ((flagsB & eligible) == eligible)
            liveB = PathReuseBegin(b, indexB, _HitGBuffer[indexB], draw ^ 4u);
    }

    PathReuseAppendRays(indexA, indexB, liveA, liveB);
}
#else
void PathReuseFinish(uint2 pixel, uint index)
{
    PathReuseScratch scratch = _PathReuseScratch[index];
    uint mode = scratch.prefixZMode >> 16u;
    if (mode == 0u)
        return;

    float4 surfaceSum = _PathReuseSurfaceSum[pixel];
    float3 prediction = float3(PathReuseUnpack(scratch.predictionXY), f16tof32(scratch.predictionZ));
    if (mode == PathReuseSkip)
    {
        surfaceSum.rgb += prediction;
        _PathReuseSurfaceSum[pixel] = surfaceSum;
        return;
    }

    float3 prefix = float3(PathReuseUnpack(scratch.prefixXY), f16tof32(scratch.prefixZMode & 0xffffu));
    float3 sample = surfaceSum.rgb - prefix;
    uint seed = PathReuseTicketSeed();
    if ((SpatialHashPcg(index ^ seed ^ 0x39ac7ca1u) & 7u) == 0u && all(isfinite(sample)))
    {
        uint ticket = index * PathReuseTicketStride + seed;
        uint previous;
        InterlockedMin(_PathReuseCells[scratch.cellIndex].ticket, ticket, previous);
        if (ticket < previous)
        {
            float3 training = clamp(sample, 0.0, 32752.0);
            scratch.predictionXY = PathReusePack(training.xy);
            scratch.predictionZ = f32tof16(training.z);
            _PathReuseScratch[index] = scratch;
        }
    }

    if (mode == PathReuseCorrect || mode == PathReuseCorrectSparse)
    {
        float residualScale = mode == PathReuseCorrectSparse ? 5.0 / 3.0 : 1.0;
        surfaceSum.rgb += residualScale * (sample - prediction);
        _PathReuseSurfaceSum[pixel] = surfaceSum;
    }
}

[numthreads(64, 1, 1)]
void CSClearPathReuse(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= PathReuseCellCount)
        return;

    PathReuseCell entry = (PathReuseCell)0;
    entry.ticket = PathReuseEmptyTicket;
    _PathReuseCells[id.x] = entry;
}

[numthreads(8, 8, 1)]
void CSFinishPathReuseContinuations(uint3 id : SV_DispatchThreadID)
{
    uint2 a, b;
    PathReusePair(id.xy, a, b);
    if (any(b >= uint2(_Width, _Height)))
        return;

    uint indexA = PathReuseIndex(a);
    uint indexB = PathReuseIndex(b);
    if ((_PathFlags[indexA] & PATH_FLAG_REUSE_DIFFUSE) != 0u)
        PathReuseFinish(a, indexA);
    if ((_PathFlags[indexB] & PATH_FLAG_REUSE_DIFFUSE) != 0u)
        PathReuseFinish(b, indexB);
}

[numthreads(64, 1, 1)]
void CSResolvePathReuse(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= PathReuseCellCount)
        return;

    PathReuseCell entry = _PathReuseCells[id.x];
    if (entry.ticket == PathReuseEmptyTicket)
        return;

    uint index = (entry.ticket - PathReuseTicketSeed()) * PathReuseTicketInverse;
    PathReuseScratch winner = _PathReuseScratch[index];
    float3 sample = float3(PathReuseUnpack(winner.predictionXY), f16tof32(winner.predictionZ));
    uint age = (uint)_CurrentSampleIndex - entry.lastTrace;
    if (entry.key != winner.cellKey || age > PathReuseMaxAge)
        entry.count = 0u;

    float3 previousMean = float3(PathReuseUnpack(entry.meanXY), PathReuseUnpack(entry.meanZError).x);
    float deviation = PathReuseMaxComponent(abs(sample - previousMean));
    entry.count = min(entry.count + 1u, 16u);
    float weight = rcp((float)entry.count);
    float3 mean = lerp(previousMean, sample, weight);
    float previousDeviation = PathReuseUnpack(entry.meanZError).y;
    float error = entry.count > 1u ? lerp(previousDeviation, deviation, weight) : 0.0;
    entry.meanXY = PathReusePack(mean.xy);
    entry.meanZError = PathReusePack(float2(mean.z, error));
    entry.key = winner.cellKey;
    entry.lastTrace = (uint)_CurrentSampleIndex;
    entry.ticket = PathReuseEmptyTicket;
    _PathReuseCells[id.x] = entry;
}
#endif

#endif
