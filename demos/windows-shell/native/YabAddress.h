#ifndef YAB_ADDRESS_H
#define YAB_ADDRESS_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Returns bytes required, 0 for no address, or -1 for invalid arguments.
   Writes exactly the returned length if output is non-null and large enough.
   The byte strings are UTF-8 and have no trailing NUL. */
__declspec(dllimport)
int32_t yab_address_v1(const uint8_t *input, int32_t input_length,
                       uint8_t *output, int32_t capacity);

#ifdef __cplusplus
}
#endif

#endif
