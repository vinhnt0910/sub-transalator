// PS5 pairing keys: loaded from this app's own pairing file, or from chiaki-ng's registry settings as a fallback.
#ifndef PS5BRIDGE_HOST_KEYS_H
#define PS5BRIDGE_HOST_KEYS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define HOST_KEY_SIZE 0x10

typedef struct host_keys_t
{
	char nickname[64];
	uint32_t target;                   // ChiakiTarget
	uint8_t regist_key[HOST_KEY_SIZE]; // -> ChiakiConnectInfo.regist_key (chiaki "rp_regist_key")
	uint8_t morning[HOST_KEY_SIZE];    // -> ChiakiConnectInfo.morning (chiaki "rp_key")
} HostKeys;

// Loads keys: first from `pairing_file` (if not NULL and present), then from chiaki-ng's registry.
// `nickname` (may be NULL) selects a console by name. Writes a reason to `error` on failure.
bool host_keys_load(const char *pairing_file, const char *nickname, HostKeys *out, char *error, size_t error_size);

// Writes keys to `pairing_file` (creates or replaces it). The file stays in the user's profile.
bool host_keys_save(const char *pairing_file, const HostKeys *keys);

#endif
