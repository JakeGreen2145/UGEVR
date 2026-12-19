/* Independent C client. Only the public include directory is needed. */
#include <ugevr/actions.h>
#include <assert.h>
#include <string.h>

static const ugevr_action_api* table;
static ugevr_action_handle previous;

static int32_t UGEVR_CALL accept(void* user, const ugevr_action_api* api, ugevr_action_handle h) {
    ugevr_actions copy = {0};
    ugevr_actions* saved = (ugevr_actions*)user;
    copy.size = sizeof(copy);
    copy.version = UGEVR_ACTION_ABI;
    assert(api->size >= sizeof(*api) && api->version == UGEVR_ACTION_ABI);
    assert(api->phase == UGEVR_PHASE_ACTIONS_READY && api->thread == UGEVR_THREAD_FRAME_OWNER);
    assert((api->capabilities & UGEVR_CAP_ACTIONS) && api->read);
    if (table) {
        copy.buttons = UGEVR_BUTTON_EAST;
        assert(api->read(previous, &copy) == UGEVR_EXPIRED && copy.buttons == 0);
    }
    assert(api->read(h, &copy) == UGEVR_OK);
    *saved = copy;
    assert(api->read(h, &copy) == UGEVR_OK && memcmp(saved, &copy, sizeof(copy)) == 0);
    previous = h;
    table = api;
    return 0;
}

ugevr_action_client c_client(ugevr_actions* saved) {
    const ugevr_action_client client = {
        sizeof(ugevr_action_client), UGEVR_ACTION_ABI, UGEVR_CAP_ACTIONS,
        UGEVR_PHASE_ACTIONS_READY, UGEVR_THREAD_FRAME_OWNER,
        {42, UGEVR_SOURCE_OPENXR, UGEVR_PROFILE_INDEX}, accept, saved
    };
    return client;
}

void check_expired(void) {
    ugevr_actions value = {0};
    value.size = sizeof(value);
    value.version = UGEVR_ACTION_ABI;
    value.trigger = 1;
    assert(table->read(previous, &value) == UGEVR_EXPIRED && value.trigger == 0);
}
