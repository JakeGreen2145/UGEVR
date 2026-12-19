// Type-check the D3D11 path only. No link step, exports, device creation,
// external handle import, driver factory or registration.
#include "Staging.h"

namespace steamxr {
// Force code generation for the complete adapter, including the virtual
// dispatch tables. Nothing in the stand-in executable references this object.
struct CompiledPath {
    D3D11Transfer transfer;
    SelectedPresent display;
    CompiledPath(Owner&, Selection);
    bool Prepare(ID3D11Device*) noexcept;
};

CompiledPath::CompiledPath(Owner& owner, Selection selection)
    : transfer(owner), display(selection, transfer) {}

bool CompiledPath::Prepare(ID3D11Device* supplied) noexcept {
    return transfer.Prepare(supplied);
}
} // namespace steamxr
