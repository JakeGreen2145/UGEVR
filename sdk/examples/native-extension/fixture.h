#pragma once
#include <ugevr/pose.h>

/* The host owns the receipt through successful stop. No queued work. */
typedef struct fixture_receipt {
    uint64_t ready, last_frame;
    void* owner;
    ugevr_status (UGEVR_CALL *request_stop)(void*);
} fixture_receipt;

typedef ugevr_status (UGEVR_CALL *fixture_query)(uint32_t, fixture_receipt*, ugevr_pose_client*);
