// 장식 인스턴스 공통 정의. 컴퓨트(DecoEval)가 쓰고 그리기 셰이더(DecoDraw)가 읽는다.
// 64바이트. C#의 DecoInst 구조체와 순서·크기가 같아야 한다.
#ifndef DECO_COMMON_INCLUDED
#define DECO_COMMON_INCLUDED

struct DecoInst
{
    float2 axisX;   // 사각형 로컬 +x 방향의 월드 벡터 (크기·회전 포함)
    float2 axisY;   // 사각형 로컬 +y 방향의 월드 벡터
    float2 origin;  // 사각형 로컬 (0,0) 모서리의 월드 위치
    float  z;       // 월드 z
    uint   flags;   // bit0 보임, bit1 점 샘플링, bit6/7 가로/세로 반복 감싸기, bit8..23 아틀라스 쪽 번호
    float4 color;   // 최종 색 (알파 = color.a * opacity)
    float4 uvRect;  // UV 사각형: xy 시작, zw 크기 (쪽 배열이면 쪽 안 좌표)
};

// 장식 상태 (128바이트). 맵·이벤트가 정하는 값이고, 카메라에 따라 바뀌는 부분은 DecoEval이 매 프레임 계산한다.
// C#의 DecoState 구조체와 순서·크기가 같아야 한다.
struct DecoState
{
    float2 pivot;      // pivotPosVec
    float2 mult;       // 시차 배율
    float2 parOff;     // parallaxOffset * trueScale / textureScale (lockScale 배수는 GPU가 곱함)
    float2 scale;      // scaleVec * trueScale (lockScale 배수는 GPU가 곱함)
    float2 childLocal; // (pivotOffsetVec + croppedPivotOffset) / trueScale
    float2 screenRel;  // 카메라 배치일 때 화면 비율 위치
    float  rot;        // startRot + rotAngle (도)
    float  z;          // 월드 z
    uint   flags;      // DecoInst 플래그 + bit2 lockScale, bit3 lockRotation, bit4 카메라 배치
    uint   pad;
    float4 color;
    float4 uvRect;
    float2 lo;         // 사각형 (0,0) 모서리: childTransform 공간
    float2 ax;         // 사각형 +x 축: childTransform 공간
    float2 ay;         // 사각형 +y 축
    float2 pad2;
};

// ---- 1e: 고정값 + 구간 ----
// 장식마다 잘 바뀌지 않는 값 (80바이트). C#의 DecoStatic과 순서·크기가 같아야 한다.
struct DecoStatic
{
    float2 lo;         // 사각형 (0,0) 모서리: childTransform 공간
    float2 ax;         // 사각형 +x 축
    float2 ay;         // 사각형 +y 축
    float2 tsm;        // trueScaleMultiplier
    float4 uvRect;
    float2 tex;        // textureScaleMultiplier
    float2 cropped;    // croppedPivotOffset
    float  startRot;
    float  z;
    uint   flags;      // DecoInst 플래그 + ST_* 플래그
    uint   pad;
};

// 구간 표: 장식 i의 속성 k는 _Track[i * TRACKS + k] = (시작값, 변화량, 끝값의 float 비트, 탐침 번호 또는 -1). 정수가 비정규 float로 바뀌지 않게 uint4로 둔다.
#define TRACKS 16
#define TR_POSX 0
#define TR_POSY 1
#define TR_POFFX 2
#define TR_POFFY 3
#define TR_PIVX 4
#define TR_PIVY 5
#define TR_ROT 6
#define TR_SCX 7
#define TR_SCY 8
#define TR_COLR 9
#define TR_COLG 10
#define TR_COLB 11
#define TR_COLA 12
#define TR_OPAC 13
#define TR_PARX 14
#define TR_PARY 15

struct TrackPatch { uint idx; uint4 v; };
struct StaticPatch { uint idx; uint3 pad; DecoStatic s; };

#define ST_LOCKSCALE 4u
#define ST_LOCKROT   8u
#define ST_CLAMP     16u
#define ST_ASPECT    32u

#define DECO_VISIBLE 1u
#define DECO_POINT   2u
#define DECO_WRAPU   64u   // 원본 텍스처 wrapModeU = Repeat: 그 축은 사각형 안으로 자르지 않고 감싸서 읽는다
#define DECO_WRAPV   128u
#define DECO_PAGE(f) (((f) >> 8) & 0xFFFFu)

#endif
