#ifndef YAB_BROWSER_BRIDGE_H
#define YAB_BROWSER_BRIDGE_H
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct yab_browser_model yab_browser_model;

/* UTF-8 JSON inputs are copied. A malformed configuration returns NULL. */
uint32_t yab_browser_abi_version(void);
yab_browser_model *yab_browser_create_v1(const uint8_t *input, int32_t length);
void yab_browser_destroy_v1(yab_browser_model *model);

/* Serialize access to each model. Apply returns 0 on success or -1 on invalid input.
 * A stale observation or offer activation succeeds with accepted:false in the reply.
 * Read returns the required size, copying only when output fits, or -1 on error.
 * Read the same reply twice without an intervening apply to size and copy it. */
int32_t yab_browser_apply_v1(yab_browser_model *model, const uint8_t *input, int32_t length);
int32_t yab_browser_read_v1(yab_browser_model *model, uint8_t *output, int32_t capacity);

/* Read the versioned logical session using the same size and copy contract.
 * Restore by passing that JSON as the session member of the create input.
 * Handles created with privateOnly return -1. */
int32_t yab_browser_session_read_v1(yab_browser_model *model, uint8_t *output, int32_t capacity);

#ifdef __cplusplus
}
#endif
#endif
