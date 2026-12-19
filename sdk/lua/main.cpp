#include "Session.h"
#include <fstream>
#include <iostream>

int main(int argc, char** argv) {
    using namespace example;
    Session session;
    constexpr ugevr::HeadPose head{0, 1.5, 0, 0, 0, 0, 1};
    if (argc == 1 || (argc == 2 && std::string_view(argv[1]) == "--off")) {
        std::cout << "disabled\n";
        return session.publish(1, 1, head).status == UGEVR_STOPPED ? 0 : 1;
    }
    std::string_view option(argv[1]);
    if (argc != 4 || (option != "--startup" && option != "--manual")) {
        std::cerr << "pose [--off | (--startup | --manual) PROFILE SCRIPT.lua]\n";
        return 2;
    }
    auto mode = option == "--startup" ? Activation::startup : Activation::manual;
    if (mode == Activation::manual && session.publish(1, 1, head).status != UGEVR_STOPPED)
        return 1;
    std::ifstream input(argv[3], std::ios::binary);
    char bytes[Script::max_source + 1];
    input.read(bytes, sizeof bytes);
    if (!input.eof() || input.bad() || !input.gcount()) {
        std::cerr << "Unreadable, empty or oversized script: " << argv[3] << '\n';
        return 2;
    }
    std::string path(argv[3]);
    auto file = path.substr(path.find_last_of("/\\") + 1);
    auto status = session.start(mode, argv[2], file, {bytes, size_t(input.gcount())}, 1);
    if (status != UGEVR_OK) {
        std::cerr << argv[2] << "/" << file << " start " << status << " " << session.error() << '\n';
        return 1;
    }
    for (uint64_t frame = 2; frame <= 3; ++frame) {
        auto sample = head;
        if (frame == 3) sample.y += 0.25;
        auto report = session.publish(1, frame, sample);
        std::cout << session.name() << " frame=" << frame << " ns=" << report.elapsed_ns;
        if (report.status != UGEVR_OK) {
            std::cout << " failed " << report.status << " " << session.error() << '\n';
            return 1;
        }
        std::cout << " value=" << session.result() << '\n';
    }
    return session.stop(session.active()) == UGEVR_OK ? 0 : 1;
}
