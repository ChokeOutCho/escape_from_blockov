// Blockov: 쿼터뷰에서 내 캐릭터를 가리는 벽·엄폐물에 디더 구멍을 낸다 (팡팡식 벽 반투명).
// 전역 값은 OccluderFade.cs가 매 프레임 넣는다.
//   _OccPlayerWS.xyz = 캐릭터 가슴 위치(월드), .w = 세기(0 끔 ~ 1)
//   _OccRadius      = 구멍 반지름(m, 캐릭터 깊이 기준). 직교(쿼터뷰)·원근(숄더뷰) 둘 다 처리
// 캐릭터보다 카메라에 가까운 픽셀만 깎는다. 그림자 패스는 그대로 둔다(벽 그림자 유지).
#ifndef BLOCKOV_OCCLUDER_DITHER_INCLUDED
#define BLOCKOV_OCCLUDER_DITHER_INCLUDED

float4 _OccPlayerWS;
float _OccRadius;

// 픽셀 깊이(카메라 앞 거리, m). 쿼터뷰는 직교 카메라라 깊이 버퍼가 선형이다
float OccEyeDepth(float deviceZ)
{
    if (unity_OrthoParams.w > 0.5)
    {
#if UNITY_REVERSED_Z
        deviceZ = 1.0 - deviceZ;
#endif
        return lerp(_ProjectionParams.y, _ProjectionParams.z, deviceZ);
    }
    return LinearEyeDepth(deviceZ, _ZBufferParams);
}

void OccluderClip(float4 positionCS)
{
    if (_OccPlayerWS.w <= 0.001) return;
    float playerDepth = -TransformWorldToView(_OccPlayerWS.xyz).z;
    if (playerDepth <= 0.1) return;
    float fragDepth = OccEyeDepth(positionCS.z);
    if (fragDepth > playerDepth - 0.6) return;

    float4 pcs = TransformWorldToHClip(_OccPlayerWS.xyz);
    float2 pndc = pcs.xy / pcs.w;
    float2 ndc = positionCS.xy / _ScaledScreenParams.xy * 2.0 - 1.0;
#if UNITY_UV_STARTS_AT_TOP
    ndc.y = -ndc.y;
#endif
    float2 d = ndc - pndc;
    d.x *= _ScaledScreenParams.x / _ScaledScreenParams.y;
    float r = _OccRadius * abs(UNITY_MATRIX_P._m11) / (unity_OrthoParams.w > 0.5 ? 1.0 : playerDepth);   // 직교: 1/orthoSize
    float dist = length(d);
    if (dist >= r) return;

    float k = saturate((r - dist) / (r * 0.35));            // 가장자리 0 → 안쪽 1
    float keep = lerp(1.0, 0.3, k * _OccPlayerWS.w);        // 안쪽은 30%만 남긴다
    // 4x4 베이어 (정수 연산 없이: Lit 일부 패스가 target 2.0)
    float2 q = fmod(floor(positionCS.xy), 4.0);
    float2 lo = fmod(q, 2.0), hi = floor(q * 0.5);
    float bayer = 4.0 * (2.0 * abs(lo.x - lo.y) + lo.y) + (2.0 * abs(hi.x - hi.y) + hi.y);
    float th = (bayer + 0.5) / 16.0;
    clip(keep - th);
}

#if defined(OCC_PASS_FORWARD)
void OccLitPassFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    OccluderClip(input.positionCS);
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#elif defined(OCC_PASS_DEPTHONLY)
half OccDepthOnlyFragment(Varyings input) : SV_TARGET
{
    OccluderClip(input.positionCS);
    return DepthOnlyFragment(input);
}
#elif defined(OCC_PASS_DEPTHNORMALS)
void OccDepthNormalsFragment(
    Varyings input
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    OccluderClip(input.positionCS);
    DepthNormalsFragment(input, outNormalWS
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#elif defined(OCC_PASS_GBUFFER)
GBufferFragOutput OccLitGBufferPassFragment(Varyings input)
{
    OccluderClip(input.positionCS);
    return LitGBufferPassFragment(input);
}
#endif

#endif
