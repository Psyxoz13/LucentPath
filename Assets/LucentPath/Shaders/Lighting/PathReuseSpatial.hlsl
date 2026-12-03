#ifndef LUCENT_PATH_REUSE_SPATIAL_INCLUDED
#define LUCENT_PATH_REUSE_SPATIAL_INCLUDED

int _PathReusePairDistance;

bool IsPathReuseReceiver(SurfaceData surface)
{
    return !IsSubsurfaceSurface(surface) &&
        surface.geometryOpacity >= 1.0 && surface.transmissionWeight <= 0.0;
}

#endif
