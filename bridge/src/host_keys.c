#include "host_keys.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

#define HOSTS_KEY L"Software\\Chiaki\\Chiaki\\registered_hosts"
#define BYTEARRAY_PREFIX L"@ByteArray("

// Qt (QSettings, Windows registry format) stores a QByteArray as the string "@ByteArray(<bytes>)" in UTF-16,
// one byte per UTF-16 code unit. Values holding NUL bytes are written as REG_BINARY, others as REG_SZ.
static bool read_qt_bytearray(HKEY key, const wchar_t *name, uint8_t *out, size_t out_size)
{
	BYTE raw[512];
	DWORD raw_size = sizeof(raw);
	DWORD type = 0;
	if(RegGetValueW(key, NULL, name, RRF_RT_ANY | RRF_NOEXPAND, &type, raw, &raw_size) != ERROR_SUCCESS)
		return false;

	const wchar_t *text = (const wchar_t *)raw;
	size_t chars = raw_size / sizeof(wchar_t);
	while(chars > 0 && text[chars - 1] == L'\0' && type == REG_SZ)
		chars--;

	size_t prefix_len = wcslen(BYTEARRAY_PREFIX);
	if(chars < prefix_len + 1 || wcsncmp(text, BYTEARRAY_PREFIX, prefix_len) != 0 || text[chars - 1] != L')')
		return false;

	size_t payload = chars - prefix_len - 1;
	if(payload != out_size)
		return false;

	for(size_t i = 0; i < payload; i++)
	{
		wchar_t c = text[prefix_len + i];
		if(c > 0xFF)
			return false;
		out[i] = (uint8_t)c;
	}
	return true;
}

static void read_string(HKEY key, const wchar_t *name, char *out, size_t out_size)
{
	wchar_t value[128];
	DWORD size = sizeof(value);
	out[0] = '\0';
	if(RegGetValueW(key, NULL, name, RRF_RT_REG_SZ, NULL, value, &size) == ERROR_SUCCESS)
		WideCharToMultiByte(CP_UTF8, 0, value, -1, out, (int)out_size, NULL, NULL);
}

static void to_hex(const uint8_t *in, size_t size, char *out)
{
	static const char digits[] = "0123456789abcdef";
	for(size_t i = 0; i < size; i++)
	{
		out[i * 2] = digits[in[i] >> 4];
		out[i * 2 + 1] = digits[in[i] & 0xF];
	}
	out[size * 2] = '\0';
}

static bool from_hex(const char *in, uint8_t *out, size_t size)
{
	if(strlen(in) < size * 2)
		return false;
	for(size_t i = 0; i < size; i++)
	{
		unsigned int value;
		if(sscanf(in + i * 2, "%2x", &value) != 1)
			return false;
		out[i] = (uint8_t)value;
	}
	return true;
}

// Pairing file: plain "key=value" lines (nickname, target, regist_key, morning; keys as hex).
static bool load_from_file(const char *path, HostKeys *out)
{
	FILE *f = fopen(path, "r");
	if(!f)
		return false;
	HostKeys keys;
	memset(&keys, 0, sizeof(keys));
	bool has_regist = false, has_morning = false;
	char line[256];
	while(fgets(line, sizeof(line), f))
	{
		line[strcspn(line, "\r\n")] = '\0';
		char *eq = strchr(line, '=');
		if(!eq)
			continue;
		*eq = '\0';
		const char *value = eq + 1;
		if(strcmp(line, "nickname") == 0)
			snprintf(keys.nickname, sizeof(keys.nickname), "%s", value);
		else if(strcmp(line, "target") == 0)
			keys.target = (uint32_t)strtoul(value, NULL, 10);
		else if(strcmp(line, "regist_key") == 0)
			has_regist = from_hex(value, keys.regist_key, sizeof(keys.regist_key));
		else if(strcmp(line, "morning") == 0)
			has_morning = from_hex(value, keys.morning, sizeof(keys.morning));
	}
	fclose(f);
	if(!has_regist || !has_morning)
		return false;
	*out = keys;
	return true;
}

bool host_keys_save(const char *pairing_file, const HostKeys *keys)
{
	char regist_hex[HOST_KEY_SIZE * 2 + 1], morning_hex[HOST_KEY_SIZE * 2 + 1];
	to_hex(keys->regist_key, sizeof(keys->regist_key), regist_hex);
	to_hex(keys->morning, sizeof(keys->morning), morning_hex);
	FILE *f = fopen(pairing_file, "w");
	if(!f)
		return false;
	bool ok = fprintf(f, "nickname=%s\ntarget=%u\nregist_key=%s\nmorning=%s\n",
		keys->nickname, keys->target, regist_hex, morning_hex) > 0;
	return fclose(f) == 0 && ok;
}

static bool load_from_chiaki_registry(const char *nickname, HostKeys *out, char *error, size_t error_size)
{
	HKEY hosts;
	if(RegOpenKeyExW(HKEY_CURRENT_USER, HOSTS_KEY, 0, KEY_READ, &hosts) != ERROR_SUCCESS)
	{
		snprintf(error, error_size, "No registered PS5 found: pair the console once in chiaki-ng (Register).");
		return false;
	}

	bool found = false;
	wchar_t sub_name[64];
	for(DWORD index = 0; !found; index++)
	{
		DWORD sub_len = sizeof(sub_name) / sizeof(sub_name[0]);
		if(RegEnumKeyExW(hosts, index, sub_name, &sub_len, NULL, NULL, NULL, NULL) != ERROR_SUCCESS)
			break;

		HKEY host;
		if(RegOpenKeyExW(hosts, sub_name, 0, KEY_READ, &host) != ERROR_SUCCESS)
			continue;

		HostKeys keys;
		memset(&keys, 0, sizeof(keys));
		read_string(host, L"server_nickname", keys.nickname, sizeof(keys.nickname));

		DWORD target = 0;
		DWORD target_size = sizeof(target);
		RegGetValueW(host, NULL, L"target", RRF_RT_REG_DWORD, NULL, &target, &target_size);
		keys.target = target;

		bool keys_ok = read_qt_bytearray(host, L"rp_regist_key", keys.regist_key, sizeof(keys.regist_key))
			&& read_qt_bytearray(host, L"rp_key", keys.morning, sizeof(keys.morning));
		RegCloseKey(host);

		if(!keys_ok)
			continue;
		if(nickname && *nickname && _stricmp(nickname, keys.nickname) != 0)
			continue;

		*out = keys;
		found = true;
	}
	RegCloseKey(hosts);

	if(!found)
		snprintf(error, error_size, "No usable pairing keys found in chiaki-ng settings%s%s.",
			nickname ? " for " : "", nickname ? nickname : "");
	return found;
}

bool host_keys_load(const char *pairing_file, const char *nickname, HostKeys *out, char *error, size_t error_size)
{
	if(pairing_file && load_from_file(pairing_file, out))
		return true;
	if(load_from_chiaki_registry(nickname, out, error, error_size))
		return true;
	snprintf(error, error_size, "PS5 is not paired yet: pair it with the 8-digit PIN first.");
	return false;
}
