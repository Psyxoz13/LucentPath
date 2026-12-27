#ifndef LUCENT_PATH_CHECKERBOARD_INCLUDED
#define LUCENT_PATH_CHECKERBOARD_INCLUDED

int _EnableCheckerboard;
int _AdaptiveWidth;
int _AdaptiveFullRate;
#ifndef LUCENT_DXR_ONLY
StructuredBuffer<uint> _AdaptiveRead;
#endif
int _FrameParity;
int _CheckerboardFullRateHistoryFrames;
int _CheckerboardPromotionPhase;
Texture2D<float4> _CheckerboardHistoryMoments;

uint AdaptivePixelSlot(uint2 pixel)
{
    return 18u + pixel.y * (uint)_AdaptiveWidth + pixel.x;
}

bool CheckerboardShadeThisFrame(uint2 pixel, int frameParity)
{
    return ((pixel.x + pixel.y + (uint)frameParity) & 1u) == 0u;
}

bool IsCheckerboardHistoryYoung(uint2 pixel)
{
    return _CheckerboardFullRateHistoryFrames > 0 &&
        _CheckerboardHistoryMoments.Load(int3(pixel, 0)).z < (float)_CheckerboardFullRateHistoryFrames;
}

bool RequiresFullRateTransmission(float transmissionWeight)
{
    return transmissionWeight > 0.5;
}

bool CheckerboardShadePixel(uint2 pixel, float transmissionWeight)
{
#ifndef LUCENT_DXR_ONLY
    if (_AdaptiveWidth > 0)
        return _AdaptiveRead[AdaptivePixelSlot(pixel)] != 0u;
#endif
    if (RequiresFullRateTransmission(transmissionWeight) || _AdaptiveFullRate != 0 || _EnableCheckerboard == 0 || CheckerboardShadeThisFrame(pixel, _FrameParity))
        return true;

    if (_CheckerboardPromotionPhase > 0)
    {
        uint phase = (uint)(_CheckerboardPromotionPhase - 1);
        if ((((pixel.x >> 1u) + pixel.y + phase) & 3u) != 0u)
            return false;
    }

    return IsCheckerboardHistoryYoung(pixel);
}

#endif
