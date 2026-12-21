#include "FixtureMirrorMatch.h"
#include <array>

int main() {
    std::array<uint32_t, 64*64> pixels{};
    pixels.fill(0xffe6610au);
    auto left=ReadFixtureEyeCode(pixels.data(),64,64);
    pixels.fill(0xff0a61e6u);
    auto right=ReadFixtureEyeCode(pixels.data(),64,64);
    const FixtureEyeCode oldLeft{230,25,10}, oldRight{10,25,230};
    if(left.green!=97 || right.green!=97 || !FixtureMirrorMatches(left,right,left,right)) return 1;
    if(FixtureMirrorMatches(left,right,oldLeft,oldRight)) return 2;
    if(FixtureMirrorMatches(left,right,oldLeft,right)) return 3;
    if(FixtureMirrorMatches(left,right,right,left)) return 4;
    if(FixtureMirrorMatches(left,right,left,{10,108,230})) return 5;
    if(FixtureMirrorMatches(left,right,left,{})) return 6;
    if(FixtureMirrorMatches(left,right,{198,97,10},right)) return 7;
    if(FixtureMirrorMatches(left,right,left,{31,97,230})) return 8;
    return 0;
}
