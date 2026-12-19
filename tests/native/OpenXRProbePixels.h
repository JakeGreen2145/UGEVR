ComPtr<Texture> Square(Warp& warp, int center, int height = 256, uint32_t marker = 0xffffffff) {
    auto desc = Color(1);
    if (marker != 0xffffffff) desc.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    desc.Width = 256;
    desc.Height = height;
    std::vector<uint32_t> pixels(256 * height, 0xff000000);
    if (center) {
        const int radius = height == 256 ? 13 : 16;
        for (int y = height/2 - radius; y < height/2 + radius; ++y)
            for (int x = center - 12; x <= center + 13; ++x)
                pixels[y * 256 + x] = marker;
    }
    ComPtr<Texture> texture;
    D3D11_SUBRESOURCE_DATA data{pixels.data(), 256 * 4};
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, &data, &texture)), "eye texture");
    return texture;
}
