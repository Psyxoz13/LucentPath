#ifndef LUCENT_ENVIRONMENT_MOTION_INCLUDED
#define LUCENT_ENVIRONMENT_MOTION_INCLUDED

float _LucentMotionTime;

float3 LucentMotionNormal(float3 normalWS, float3 positionWS)
{
    float2 direction = _MotionDirection.xy;
    direction *= rsqrt(max(dot(direction, direction), 1e-6));
    float2 lateral = float2(-direction.y, direction.x);
    float time = _LucentMotionTime * _MotionSpeed;
    float2 domain = float2(dot(positionWS.xz, direction), dot(positionWS.xz, lateral)) * _MotionScale;
#if defined(LUCENT_WATER)
    float4 longitudinal = float4(7.1, 15.7, 28.3, 51.2);
    float4 transverse = float4(1.9, -6.2, 11.7, -21.4);
    float4 phase = longitudinal * (domain.x - time * float4(1.0, 0.87, 0.76, 0.69)) + transverse * domain.y;
    float4 slopes = cos(phase) * float4(0.54, 0.37, 0.25, 0.15);
    float2 gradient = direction * dot(slopes, float4(1, 1, 1, 1)) + lateral * dot(slopes, transverse / longitudinal);
    float3 perturbation = -float3(gradient.x, 0, gradient.y);
#else
    float phase = domain.x * 2.3 + positionWS.y * 3.7 - time * 4.1;
    float gust = 0.65 + 0.35 * sin(domain.x * 0.4 - time * 1.3);
    float2 flutter = float2(sin(phase), sin(domain.y * 4.7 + phase * 1.73));
    float2 bend = gust * (direction * flutter.x + lateral * flutter.y * 0.5);
    float3 perturbation = float3(bend.x, gust * flutter.y, bend.y);
#endif
    perturbation -= normalWS * dot(normalWS, perturbation);
    return normalize(normalWS + perturbation * _MotionStrength);
}

#endif
