// Included by the packaged D3D11 host inside its namespace.
HOST_API int UgevrXr11EnableActions(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || h->issued || h->stopping || h->actions.enabled ||
        h->status.phase != Phase::Created) return 0;
    h->actions.enabled = true;
    return 1;
}

HOST_API int UgevrXr11ReadActions(void* token, const Frame* expected, ActionPair* pair, uint64_t* epoch) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!expected || !pair || !epoch) return 0;
    *pair = {};
    *epoch = 0;
    if (!h || h->busy || h->stopping || h->status.phase != Phase::Running) return 0;
    return h->actions.Read(*expected, *pair, *epoch);
}
