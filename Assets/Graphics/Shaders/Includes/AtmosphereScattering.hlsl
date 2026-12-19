#ifndef SOLARSYSTEM_ATMOSPHERE_SCATTERING_INCLUDED
#define SOLARSYSTEM_ATMOSPHERE_SCATTERING_INCLUDED

// GPU side of AtmosphereModel.cs: the same table mappings, sample distribution and
// march. Change both together. Lengths are kilometres of the real Earth; PlanetAtmosphere
// sets every global here, constants included, from AtmosphereModel.

TEXTURE2D(_AtmosphereTransmittance);
TEXTURE2D(_AtmosphereMultiScattering);
TEXTURE2D(_AtmosphereIrradiance);
// sampler_LinearClamp comes from URP's Core.hlsl.

float _AtmosphereEnabled;        // 0 until the tables exist
float4 _AtmosphereCentre;        // xyz: planet centre minus camera, scene metres; w: km per scene metre
float4 _AtmosphereSunDirection;  // xyz: from the planet to the Sun
float4 _AtmosphereRadii;         // ground, top, ozone centre, ozone half width
float4 _AtmosphereRayleigh;      // rgb: scattering per km at sea level; w: 1 / scale height
float4 _AtmosphereMie;           // scattering, extinction, 1 / scale height, anisotropy
float4 _AtmosphereOzone;         // rgb: absorption per km at the layer's centre; w: Sun's angular radius
float4 _AtmosphereTableSizes;    // transmittance width and height, multiple scattering, irradiance

// Clouds (CloudLayer.cs, EarthClouds.compute). The cover cube is in the cloud layer's
// own axes, which turn with the planet and drift slowly over it.
TEXTURECUBE(_AtmosphereCloudCover);
TEXTURE3D(_AtmosphereCloudDetail);
float4x4 _AtmosphereCloudFrame;  // world direction to cloud axes
float4 _AtmosphereCloud;         // base radius km, greatest optical depth (0: no clouds), asymmetry, km per texel of the cover
float4 _AtmosphereCloudShape;    // highest top radius km, thinnest column km, km of thickness per optical depth, most steps per stretch
float4 _AtmosphereMoonlight;     // xyz: from the planet to the Moon; w: moonlight over sunlight (illuminance)
float _AtmosphereNightSky;       // the moonless night sky's light over sunlight

#define ATMOSPHERE_GROUND _AtmosphereRadii.x
#define ATMOSPHERE_TOP _AtmosphereRadii.y

float AtmosphereTexel(float x, float n)
{
    return (saturate(x) * (n - 1.0) + 0.5) / n;
}

float3 AtmosphereTransmittanceToTop(float r, float mu)
{
    float ground = ATMOSPHERE_GROUND, top = ATMOSPHERE_TOP;
    r = clamp(r, ground, top);
    float topHorizon = sqrt(top * top - ground * ground);
    float rho = sqrt(max(r * r - ground * ground, 0.0));
    float d = max(-r * mu + sqrt(max(r * r * (mu * mu - 1.0) + top * top, 0.0)), 0.0);
    float dMin = top - r, dMax = rho + topHorizon;
    float2 uv = float2(AtmosphereTexel((d - dMin) / (dMax - dMin), _AtmosphereTableSizes.x),
                       AtmosphereTexel(rho / topHorizon, _AtmosphereTableSizes.y));
    return SAMPLE_TEXTURE2D_LOD(_AtmosphereTransmittance, sampler_LinearClamp, uv, 0).rgb;
}

float AtmosphereSunVisibility(float r, float mu)
{
    float ground = ATMOSPHERE_GROUND;
    float horizon = -sqrt(max(1.0 - ground * ground / (r * r), 0.0));
    return smoothstep(-_AtmosphereOzone.w, _AtmosphereOzone.w, mu - horizon);
}

float3 AtmosphereSunlight(float r, float mu)
{
    return AtmosphereTransmittanceToTop(r, mu) * AtmosphereSunVisibility(r, mu);
}

float3 AtmosphereMultipleScattering(float r, float muSun)
{
    float y = (clamp(r, ATMOSPHERE_GROUND, ATMOSPHERE_TOP) - ATMOSPHERE_GROUND) / (ATMOSPHERE_TOP - ATMOSPHERE_GROUND);
    float2 uv = float2(AtmosphereTexel(muSun * 0.5 + 0.5, _AtmosphereTableSizes.z), AtmosphereTexel(y, _AtmosphereTableSizes.z));
    return SAMPLE_TEXTURE2D_LOD(_AtmosphereMultiScattering, sampler_LinearClamp, uv, 0).rgb;
}

// Optical depth of the cloud column in a world direction from the centre, as seen with
// pixels of the given size (km). Up close, tiling noise at three scales eats into the
// edges of the cover, differently at each radius (km), which gives the clouds sides and
// tops; each scale fades out before a pixel is too big to resolve it.
float AtmosphereCloudDepth(float3 directionWS, float radius, float footprint)
{
    float3 p = mul((float3x3)_AtmosphereCloudFrame, directionWS);
    float lod = max(log2(max(footprint, 1e-3) / _AtmosphereCloud.w), 0.0);
    float cover = SAMPLE_TEXTURECUBE_LOD(_AtmosphereCloudCover, sampler_LinearClamp, p, lod).r;
    float edge = 4.0 * cover * (1.0 - cover);
    if (edge > 0.01 && footprint < 8.0)
    {
        static const float3 repeats = float3(256.0, 64.0, 16.0); // km per tile
        static const float3 strengths = float3(0.45, 0.30, 0.18);
        float3 q = p * radius;
        float detail = 0.0;
        for (int i = 0; i < 3; i++)
        {
            float weight = saturate(repeats[i] / (32.0 * footprint));
            weight *= weight;
            if (weight > 0.1)
                detail += (SAMPLE_TEXTURE3D_LOD(_AtmosphereCloudDetail, sampler_LinearRepeat, q / repeats[i], 0).r - 0.5) * strengths[i] * weight;
        }
        cover = saturate(cover + detail * edge);
    }
    return cover * cover * _AtmosphereCloud.y;
}

float AtmosphereCloudReflectance(float opticalDepth, float mu0)
{
    float a = (1.0 - _AtmosphereCloud.z) * opticalDepth;
    return a / (a + 2.0 * max(mu0, 0.05));
}

// Sunlight on the ground at sea level and the sky's light on level ground there, both
// per unit of sunlight above the atmosphere, under the clouds between that ground and the
// Sun. Without an atmosphere: 1 and 0.
void AtmosphereGroundLight(float muSun, float3 normalWS, float3 sunWS, out float3 sunlight, out float3 skylight)
{
    sunlight = 1.0;
    skylight = 0.0;
    if (_AtmosphereEnabled > 0.5)
    {
        sunlight = AtmosphereSunlight(ATMOSPHERE_GROUND, muSun);
        float2 uv = float2(AtmosphereTexel(muSun * 0.5 + 0.5, _AtmosphereTableSizes.w), 0.5);
        skylight = SAMPLE_TEXTURE2D_LOD(_AtmosphereIrradiance, sampler_LinearClamp, uv, 0).rgb;
        if (_AtmosphereCloud.y > 0.0 && muSun > 0.0)
        {
            // Where the ray to the Sun crosses the body of the clouds, a km above their base.
            float body = _AtmosphereCloud.x + 1.0;
            float climb = (body - ATMOSPHERE_GROUND) / max(muSun, 0.1);
            float3 above = normalize(normalWS * ATMOSPHERE_GROUND + sunWS * climb);
            float through = 1.0 - AtmosphereCloudReflectance(AtmosphereCloudDepth(above, body, 6.0), muSun);
            sunlight *= through;
            skylight *= through;
        }
    }
}

float AtmosphereRayleighPhase(float cosTheta)
{
    return 3.0 / (16.0 * PI) * (1.0 + cosTheta * cosTheta);
}

float AtmosphereMiePhase(float cosTheta)
{
    float g = _AtmosphereMie.w;
    float k = 3.0 / (8.0 * PI) * (1.0 - g * g) / (2.0 + g * g);
    return k * (1.0 + cosTheta * cosTheta) / pow(1.0 + g * g - 2.0 * g * cosTheta, 1.5);
}

// The part of a ray inside the air, as distances s from its closest point to the centre
// (AtmosphereModel.Interval). The origin enters only through `along` and `closest`.
bool AtmosphereInterval(float3 origin, float3 direction, out float3 closest, out float d2,
                        out float sStart, out float sEnd, out bool hitsGround)
{
    float ground = ATMOSPHERE_GROUND, top = ATMOSPHERE_TOP;
    float along = dot(origin, direction);
    closest = origin - direction * along;
    d2 = dot(closest, closest);
    sStart = 0.0;
    sEnd = 0.0;
    hitsGround = false;
    if (d2 >= top * top)
        return false;
    float sTop = sqrt(top * top - d2);
    sStart = max(along, -sTop);
    sEnd = sTop;
    if (d2 < ground * ground)
    {
        float sGround = -sqrt(ground * ground - d2);
        if (sStart < sGround)
        {
            sEnd = sGround;
            hitsGround = true;
        }
        else if (sStart < -sGround)
            return false;
    }
    return sEnd > sStart;
}

float AtmosphereWarp(float s) { return sign(s) * sqrt(abs(s)); }
float AtmosphereUnwarp(float g) { return g * abs(g); }

// To the top from the point |s| past the ray's closest point, moving away from it.
float3 AtmosphereOutward(float d2, float s)
{
    float r = sqrt(d2 + s * s);
    return AtmosphereTransmittanceToTop(r, s / r);
}

// Transmittance of the air between the points at a and b (a < b) on a ray, with no
// ground between them (AtmosphereModel.TransmittanceBetween).
float3 AtmosphereTransmittanceBetween(float d2, float a, float b)
{
    if (a >= 0.0)
        return min(AtmosphereOutward(d2, a) / max(AtmosphereOutward(d2, b), 1e-30), 1.0);
    if (b <= 0.0)
        return min(AtmosphereOutward(d2, -b) / max(AtmosphereOutward(d2, -a), 1e-30), 1.0);
    float3 lowest = AtmosphereTransmittanceToTop(sqrt(d2), 0.0);
    return min(lowest / max(AtmosphereOutward(d2, -a), 1e-30), 1.0) * min(lowest / max(AtmosphereOutward(d2, b), 1e-30), 1.0);
}

float AtmosphereCloudProfile(float x)
{
    return x <= 0.0 || x >= 1.0 ? 0.0 : min(min(x / 0.1, 1.0), (1.0 - x) / 0.6) / 0.65;
}

float AtmosphereCloudBelow(float x)
{
    x = saturate(x);
    float area = x < 0.1 ? x * x / 0.2
               : x < 0.4 ? 0.05 + (x - 0.1)
               : 0.35 + (0.36 - (1.0 - x) * (1.0 - x)) / 1.2;
    return area / 0.65;
}

// Extinction per km at a point (km from the centre, world axes, at radius r), with the
// optical depth of its column and the share of that depth below the point (CloudLayer).
float AtmosphereCloudDensity(float3 position, float r, float footprint, out float column, out float below)
{
    column = AtmosphereCloudDepth(position / r, r, footprint);
    below = 0.0;
    if (column <= 0.0)
        return 0.0;
    float thickness = _AtmosphereCloudShape.y + _AtmosphereCloudShape.z * column;
    float x = (r - _AtmosphereCloud.x) / thickness;
    below = AtmosphereCloudBelow(x);
    return column / thickness * AtmosphereCloudProfile(x);
}

// One stretch [a, b] of a ray inside the cloud layer, marched from a. Steps are short
// near the camera and grow with distance, with at least six across the stretch; the last
// allowed step takes whatever is left. Adds the clouds' light (dimmed by the air back to
// the ray's start and by the cloud in front) and multiplies `through` by what the stretch
// lets pass. The source is CloudLayer.SourceDown for rays going down and SourceUp for
// rays going up, lit by the Sun, the Moon and the sky.
void AtmosphereCloudStretch(float3 closest, float3 direction, float d2, float a, float b, float sStart, float sCamera,
                            float pixelAngle, float3 sun, bool lit, inout float3 radiance, inout float through)
{
    if (b <= a)
        return;
    float3 airA = 1.0, airB = 1.0, sunlight = 0.0, moonlight = 0.0, skylight = 0.0;
    float mu0 = 0.0, muMoon = 0.0;
    float3 middle = closest + direction * (0.5 * (a + b));
    float middleRadius = length(middle);
    // Clear sky over the whole stretch: a mip of the cover that spans the ground under
    // it holds the mean, and a mean of zero means no cloud at all.
    float along = dot(middle, direction) / middleRadius;
    float span = (b - a) * sqrt(saturate(1.0 - along * along)) + pixelAngle * max(a - sCamera, 0.0);
    float spanLod = log2(max(span, _AtmosphereCloud.w) / _AtmosphereCloud.w) + 1.5;
    float3 middleAxes = mul((float3x3)_AtmosphereCloudFrame, middle / middleRadius);
    if (SAMPLE_TEXTURECUBE_LOD(_AtmosphereCloudCover, sampler_LinearClamp, middleAxes, spanLod).r <= 0.0)
        return;
    if (lit)
    {
        if (a > sStart)
            airA = AtmosphereTransmittanceBetween(d2, sStart, a);
        airB = AtmosphereTransmittanceBetween(d2, sStart, b);
        mu0 = dot(middle, sun) / middleRadius;
        muMoon = dot(middle, _AtmosphereMoonlight.xyz) / middleRadius;
        sunlight = AtmosphereSunlight(middleRadius, mu0) * max(mu0, 0.0);
        moonlight = AtmosphereSunlight(middleRadius, muMoon) * (max(muMoon, 0.0) * _AtmosphereMoonlight.w);
        float2 uv = float2(AtmosphereTexel(mu0 * 0.5 + 0.5, _AtmosphereTableSizes.w), 0.5);
        skylight = SAMPLE_TEXTURE2D_LOD(_AtmosphereIrradiance, sampler_LinearClamp, uv, 0).rgb + _AtmosphereNightSky;
    }
    // Far away a pixel is wider than the detail of the clouds: four steps across do.
    float across = pixelAngle * max(a - sCamera, 0.0) > 1.5 ? 4.0 : 6.0;
    float crossing = max((b - a) / across, 0.2);
    int most = (int)_AtmosphereCloudShape.w;
    float shade = -1.0;
    float s = a;
    for (int i = 0; i < most && s < b; i++)
    {
        float dt = clamp(max(s - sCamera, 0.0) * 0.15, 0.2, crossing);
        if (i == most - 1)
            dt = b - s;
        dt = min(dt, b - s);
        float sMid = s + 0.5 * dt;
        s += dt;
        float3 position = closest + direction * sMid;
        float r = sqrt(d2 + sMid * sMid);
        float footprint = max(pixelAngle * max(sMid - sCamera, 0.0), 0.25 * dt);
        float column, below;
        float density = AtmosphereCloudDensity(position, r, footprint, column, below);
        if (density <= 0.0)
            continue;
        float stepThrough = exp(-density * dt);
        if (lit)
        {
            float3 normal = position / r;
            float a1 = (1.0 - _AtmosphereCloud.z) * column;
            float reflected = a1 / (a1 + 2.0 * max(mu0, 0.05));
            float reflectedMoon = a1 / (a1 + 2.0 * max(muMoon, 0.05));
            // Thicker cloud towards the Sun shades this column. Looked up once per
            // stretch, at the first cloud the ray meets: the one the eye sees.
            if (shade < 0.0)
            {
                shade = 1.0;
                if (mu0 > 0.0)
                {
                    float3 tangent = sun - normal * mu0;
                    float reach = 12.0 / r * min(1.0 / max(mu0, 0.1), 6.0);
                    float sunward = AtmosphereCloudDepth(normalize(normal + tangent * reach), r, max(footprint, 4.0));
                    shade = exp(-0.05 * max(sunward - column, 0.0));
                }
            }
            float normDown = 1.0 - (1.0 - exp(-column)) / column;
            float normUp = 1.0 - exp(-column);
            float3 down = (sunlight * (reflected * shade) + moonlight * reflectedMoon + skylight * (a1 / (a1 + 1.2))) * (below / normDown);
            float3 up = (sunlight * max(1.0 - reflected - exp(-column / max(mu0, 0.05)), 0.0)
                       + moonlight * max(1.0 - reflectedMoon - exp(-column / max(muMoon, 0.05)), 0.0)) / normUp + skylight * 0.3;
            // Rays going down see the lit tops, rays going up the light that came through.
            float downward = saturate(0.5 - 2.0 * dot(direction, normal));
            float3 air = lerp(airA, airB, (sMid - a) / (b - a));
            radiance += air * (through * (1.0 - stepThrough)) * lerp(up, down, downward) / PI;
        }
        through *= stepThrough;
    }
}

// The cloud layer along a ray over [sStart, sEnd]: up to two stretches, before and after
// the ray dips under the cloud base. Returns the clouds' light towards the ray's start,
// the stretches (x..y and z..w, empty when the first is not less than the second), and
// the clouds' transmittance after the first stretch and after both.
float3 AtmosphereClouds(float3 closest, float3 direction, float d2, float sStart, float sEnd, float sCamera,
                        float pixelAngle, float3 sun, bool lit, out float4 stretches, out float2 through)
{
    stretches = 0.0;
    through = 1.0;
    float3 radiance = 0.0;
    float top = _AtmosphereCloudShape.x, base = _AtmosphereCloud.x;
    if (_AtmosphereCloud.y <= 0.0 || d2 >= top * top)
        return radiance;
    float sTop = sqrt(top * top - d2);
    if (d2 >= base * base)
        stretches = float4(max(-sTop, sStart), min(sTop, sEnd), 0.0, 0.0);
    else
    {
        float sBase = sqrt(base * base - d2);
        stretches = float4(max(-sTop, sStart), min(-sBase, sEnd), max(sBase, sStart), min(sTop, sEnd));
    }
    float passed = 1.0;
    AtmosphereCloudStretch(closest, direction, d2, stretches.x, stretches.y, sStart, sCamera, pixelAngle, sun, lit, radiance, passed);
    through.x = passed;
    AtmosphereCloudStretch(closest, direction, d2, stretches.z, stretches.w, sStart, sCamera, pixelAngle, sun, lit, radiance, passed);
    through.y = passed;
    return radiance;
}

// The clouds' transmittance in front of the point at s (AtmosphereClouds' results).
float AtmosphereCloudsBefore(float s, float4 stretches, float2 through)
{
    float passed = 1.0;
    if (stretches.y > stretches.x)
        passed = lerp(1.0, through.x, saturate((s - stretches.x) / (stretches.y - stretches.x)));
    if (stretches.w > stretches.z)
        passed = lerp(passed, through.y, saturate((s - stretches.z) / (stretches.w - stretches.z)));
    return passed;
}

// Light scattered towards the origin over [sStart, sEnd], per unit of solar illuminance
// (AtmosphereModel.March without the table's isotropic branch; the model has no clouds).
// With clouds, the air behind them is dimmed by what they let pass, and the air under
// them gets only the sunlight they let through.
float3 AtmosphereInscatter(float3 closest, float3 direction, float d2, float sStart, float sEnd, float3 sun, int steps,
                           float4 cloudStretches, float2 cloudThrough)
{
    bool cloudy = _AtmosphereCloud.y > 0.0;
    float cloudBody = _AtmosphereCloud.x + 1.0;
    float cosTheta = dot(direction, sun);
    float phaseR = AtmosphereRayleighPhase(cosTheta);
    float phaseM = AtmosphereMiePhase(cosTheta);
    float sunAlong = cosTheta, sunAcross = dot(closest, sun);
    float gStart = AtmosphereWarp(sStart), gEnd = AtmosphereWarp(sEnd);
    float gStep = (gEnd - gStart) / steps;
    float3 radiance = 0.0, through = 1.0;
    float sPrevious = sStart;
    for (int k = 0; k < steps; k++)
    {
        float g0 = gStart + gStep * k;
        float sNext = AtmosphereUnwarp(g0 + gStep);
        float s = AtmosphereUnwarp(g0 + 0.5 * gStep);
        float ds = sNext - sPrevious;
        sPrevious = sNext;

        float r = sqrt(d2 + s * s);
        float altitude = max(r - ATMOSPHERE_GROUND, 0.0);
        float muSun = (sunAcross + sunAlong * s) / r;
        float3 rayleigh = _AtmosphereRayleigh.rgb * exp(-altitude * _AtmosphereRayleigh.w);
        float densityM = exp(-altitude * _AtmosphereMie.z);
        float densityO = max(0.0, 1.0 - abs(altitude - _AtmosphereRadii.z) / _AtmosphereRadii.w);
        float3 scattering = rayleigh + _AtmosphereMie.x * densityM;
        float3 extinction = rayleigh + _AtmosphereMie.y * densityM + _AtmosphereOzone.rgb * densityO;

        float3 sunlight = AtmosphereSunlight(r, muSun);
        float clouds = 1.0;
        if (cloudy)
        {
            clouds = AtmosphereCloudsBefore(s, cloudStretches, cloudThrough);
            if (r < cloudBody && muSun > 0.0 && clouds > 0.003)
            {
                // Cloud between this air and the Sun, as on the ground (AtmosphereGroundLight).
                float3 above = normalize(closest + direction * s + sun * ((cloudBody - r) / max(muSun, 0.1)));
                sunlight *= 1.0 - AtmosphereCloudReflectance(AtmosphereCloudDepth(above, cloudBody, 8.0), muSun); // 8 km: the cover alone, no detail
            }
        }
        float3 source = (rayleigh * phaseR + _AtmosphereMie.x * densityM * phaseM) * sunlight
                      + AtmosphereMultipleScattering(r, muSun) * scattering;
        float3 stepThrough = exp(-extinction * ds);
        radiance += source * through * (clouds * (1.0 - stepThrough)) / extinction;
        through *= stepThrough;
    }
    return radiance;
}

#endif
