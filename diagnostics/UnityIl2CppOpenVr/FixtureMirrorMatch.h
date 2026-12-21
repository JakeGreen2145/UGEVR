#pragma once
#include <algorithm>
#include <cstdint>
#include <cstddef>

enum FixtureMirrorResult {
    FixtureMirrorNoPresent = -31,
    FixtureMirrorChangedPresent = -32,
    FixtureMirrorWrongCode = -33,
    FixtureMirrorInvalid = -34,
    FixtureMirrorCopiesHeld = -35,
    FixtureMirrorLateCompletion = -36
};

struct FixtureEyeCode {
    uint32_t red{},green{},blue{};
};

inline FixtureEyeCode ReadFixtureEyeCode(const uint32_t* bgra,unsigned width,unsigned height) {
    if(!bgra || width<64 || height<64) return {};
    constexpr unsigned points[][2]={{22,22},{50,22},{78,22},{22,50},{78,50},{22,78},{50,78},{78,78},{32,32}};
    unsigned red[9]{},green[9]{},blue[9]{};
    for(unsigned i=0;i<9;++i) {
        const auto p=bgra[std::size_t(points[i][1]*height/100)*width+points[i][0]*width/100];
        red[i]=(p>>16)&255u; green[i]=(p>>8)&255u; blue[i]=p&255u;
    }
    std::sort(red,red+9);
    std::sort(green,green+9);
    std::sort(blue,blue+9);
    return {red[4],green[4],blue[4]};
}

inline unsigned FixtureCodeDistance(unsigned a,unsigned b) { return a>b ? a-b : b-a; }

inline bool FixtureEyePair(FixtureEyeCode left,FixtureEyeCode right) {
    return left.red>=190 && left.blue<=105 && left.red>=left.blue+105 &&
           right.blue>=190 && right.red<=105 && right.blue>=right.red+105 &&
           FixtureCodeDistance(left.green,right.green)<=4;
}

inline bool FixtureMirrorMatches(FixtureEyeCode left,FixtureEyeCode right,FixtureEyeCode mirrorLeft,FixtureEyeCode mirrorRight) {
    return FixtureEyePair(left,right) && FixtureEyePair(mirrorLeft,mirrorRight) &&
           FixtureCodeDistance(left.green,mirrorLeft.green)<=10 &&
           FixtureCodeDistance(right.green,mirrorRight.green)<=10 &&
           FixtureCodeDistance(left.red,mirrorLeft.red)<=10 &&
           FixtureCodeDistance(left.blue,mirrorLeft.blue)<=10 &&
           FixtureCodeDistance(right.red,mirrorRight.red)<=10 &&
           FixtureCodeDistance(right.blue,mirrorRight.blue)<=10;
}
