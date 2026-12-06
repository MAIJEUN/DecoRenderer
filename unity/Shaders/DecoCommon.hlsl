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
    uint   flags;   // bit0 보임, bit1 점 샘플링, bit8..23 아틀라스 쪽 번호
    float4 color;   // 최종 색 (알파 = color.a * opacity)
    float4 uvRect;  // UV 사각형: xy 시작, zw 크기 (쪽 배열이면 쪽 안 좌표)
};

#define DECO_VISIBLE 1u
#define DECO_POINT   2u
#define DECO_PAGE(f) (((f) >> 8) & 0xFFFFu)

#endif
