// Pixel centers for a fixed white 0.25 m square at z=1. The hand-derived
// positions are independent of the managed projection and submitted views.
constexpr UINT width = 128, height = 64;
std::atomic<unsigned> pairNumber{1};
constexpr unsigned centers[3][2] = {{70, 58}, {62, 50}, {78, 66}};

bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    const auto center = centers[pairNumber.load() - 1][eye];
    const BYTE color = x >= center - 8 && x < center + 8 && y >= 24 && y < 40 ? 255 : 0;
    return pixel[0] == color && pixel[1] == color && pixel[2] == color && pixel[3] == 255;
}
