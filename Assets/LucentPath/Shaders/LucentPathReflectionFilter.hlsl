#ifndef LUCENT_PATH_REFLECTION_FILTER_INCLUDED
#define LUCENT_PATH_REFLECTION_FILTER_INCLUDED

static const float REFLECTION_ID_ROUGHNESS = 0.1;

float GetSpecularBlurRadiusCurve(float roughness)
{
    return (1.0 - exp2(-200.0 * roughness * roughness)) * sqrt(saturate(roughness));
}

float ReflectionHistoryRadius(float roughness, float prePassRadius)
{
    return max(1.0, prePassRadius * GetSpecularBlurRadiusCurve(roughness));
}

#endif
