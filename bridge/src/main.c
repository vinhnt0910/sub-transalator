// ps5bridge: PS5 Remote Play client for PS5 Sub Translator, built on chiaki-ng's libchiaki.
// Video only (no audio, no controller input). Three modes:
//
//   ps5bridge pair     --host IP --account-id BASE64 --pin 12345678 --keys FILE
//       Pairs with the PS5 (Settings > System > Remote Play > Link Device) and saves the keys to FILE.
//   ps5bridge stream   --host IP [--keys FILE] [--res 720|1080|540] [--fps 15] [--hw d3d11va]
//                      [--bitrate KBPS] [--codec h264|h265]
//       Streams continuously; every decoded frame (at most --fps per second) goes to shared memory
//       "Local\Ps5SubTranslatorFrame" as BGRA. Status lines on stdout. Stops when stdin closes.
//   ps5bridge snapshot --host IP [--keys FILE] [--out frame.bmp] [--skip 60]
//       Connects, saves one frame as BMP and exits (diagnostics).
//
// Keys come from FILE when given and present, otherwise from chiaki-ng's saved pairing.

#include "frame_output.h"
#include "host_keys.h"

#include <chiaki/base64.h>
#include <chiaki/ffmpegdecoder.h>
#include <chiaki/log.h>
#include <chiaki/regist.h>
#include <chiaki/session.h>

#include <stdarg.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

typedef enum { MODE_STREAM, MODE_SNAPSHOT, MODE_PAIR } Mode;

typedef struct bridge_t
{
	ChiakiLog log;
	ChiakiFfmpegDecoder decoder;
	Mode mode;
	const char *out_path;
	int skip_frames;
	ULONGLONG min_frame_interval_ms;
	ULONGLONG last_frame_ms;
	FrameShm *shm;
	atomic_int frames_seen;
	atomic_bool frame_saved;
	atomic_bool quit;
	atomic_int quit_code;
} Bridge;

static Bridge bridge;

// Status lines for the C# app: "STATUS <WORD> [details]". Flushed so the parent sees them immediately.
static void status(const char *fmt, ...)
{
	va_list args;
	va_start(args, fmt);
	fputs("STATUS ", stdout);
	vfprintf(stdout, fmt, args);
	fputc('\n', stdout);
	fflush(stdout);
	va_end(args);
}

static void log_cb(ChiakiLogLevel level, const char *msg, void *user)
{
	(void)user;
	fprintf(stderr, "[%c] %s\n", chiaki_log_level_char(level), msg);
	fflush(stderr);
}

static void event_cb(ChiakiEvent *event, void *user)
{
	Bridge *b = user;
	switch(event->type)
	{
		case CHIAKI_EVENT_CONNECTED:
			status("CONNECTED");
			break;
		case CHIAKI_EVENT_LOGIN_PIN_REQUEST:
			status("ERROR LOGIN_PIN_REQUIRED");
			atomic_store(&b->quit_code, 8);
			atomic_store(&b->quit, true);
			break;
		case CHIAKI_EVENT_QUIT:
			status("QUIT %s%s%s", chiaki_quit_reason_string(event->quit.reason),
				event->quit.reason_str ? " - " : "", event->quit.reason_str ? event->quit.reason_str : "");
			if(chiaki_quit_reason_is_error(event->quit.reason))
				atomic_store(&b->quit_code, 9);
			atomic_store(&b->quit, true);
			break;
		default:
			break;
	}
}

static void frame_available_cb(ChiakiFfmpegDecoder *decoder, void *user)
{
	Bridge *b = user;
	int32_t frames_lost = 0;
	ChiakiFfmpegFrame frame = chiaki_ffmpeg_decoder_pull_frame(decoder, &frames_lost);
	if(!frame.frame)
		return;

	int seen = atomic_fetch_add(&b->frames_seen, 1) + 1;
	if(seen == 1)
		status("VIDEO %d %d %s", frame.frame->width, frame.frame->height, frame.frame->hw_frames_ctx ? "gpu" : "cpu");

	if(b->mode == MODE_STREAM)
	{
		ULONGLONG now = GetTickCount64();
		if(now - b->last_frame_ms >= b->min_frame_interval_ms && !frame.recovered)
		{
			b->last_frame_ms = now;
			frame_shm_write(b->shm, frame.frame);
		}
	}
	else if(seen >= b->skip_frames && !atomic_load(&b->frame_saved) && !frame.recovered)
	{
		if(frame_output_save_bmp(frame.frame, b->out_path))
		{
			status("SAVED %s", b->out_path);
			atomic_store(&b->frame_saved, true);
		}
	}
	av_frame_free(&frame.frame);
}

// Stream mode: the parent stops us by closing our stdin (or writing "quit").
static DWORD WINAPI stdin_watch(LPVOID param)
{
	(void)param;
	char buf[64];
	DWORD read;
	HANDLE in = GetStdHandle(STD_INPUT_HANDLE);
	while(ReadFile(in, buf, sizeof(buf), &read, NULL) && read > 0)
	{
		if(strncmp(buf, "quit", 4) == 0)
			break;
	}
	atomic_store(&bridge.quit, true);
	return 0;
}

static const char *arg_value(int argc, char **argv, const char *name, const char *fallback)
{
	for(int i = 1; i < argc - 1; i++)
		if(strcmp(argv[i], name) == 0)
			return argv[i + 1];
	return fallback;
}

static ChiakiVideoResolutionPreset resolution_preset(const char *res)
{
	if(strcmp(res, "1080") == 0)
		return CHIAKI_VIDEO_RESOLUTION_PRESET_1080p;
	if(strcmp(res, "540") == 0)
		return CHIAKI_VIDEO_RESOLUTION_PRESET_540p;
	return CHIAKI_VIDEO_RESOLUTION_PRESET_720p;
}

// ---------------------------------------------------------------- pairing

typedef struct pair_state_t
{
	HANDLE done;
	bool success;
	HostKeys keys;
} PairState;

static void regist_cb(ChiakiRegistEvent *event, void *user)
{
	PairState *state = user;
	if(event->type == CHIAKI_REGIST_EVENT_TYPE_FINISHED_SUCCESS && event->registered_host)
	{
		ChiakiRegisteredHost *host = event->registered_host;
		memset(&state->keys, 0, sizeof(state->keys));
		snprintf(state->keys.nickname, sizeof(state->keys.nickname), "%s", host->server_nickname);
		state->keys.target = (uint32_t)host->target;
		memcpy(state->keys.regist_key, host->rp_regist_key, sizeof(state->keys.regist_key));
		memcpy(state->keys.morning, host->rp_key, sizeof(state->keys.morning));
		state->success = true;
	}
	SetEvent(state->done);
}

static int run_pair(int argc, char **argv)
{
	const char *host = arg_value(argc, argv, "--host", NULL);
	const char *account_b64 = arg_value(argc, argv, "--account-id", NULL);
	const char *pin_text = arg_value(argc, argv, "--pin", NULL);
	const char *keys_file = arg_value(argc, argv, "--keys", NULL);
	if(!host || !account_b64 || !pin_text || !keys_file)
	{
		status("ERROR USAGE pair needs --host --account-id --pin --keys");
		return 1;
	}

	ChiakiRegistInfo info;
	memset(&info, 0, sizeof(info));
	info.target = CHIAKI_TARGET_PS5_1;
	info.host = host;
	info.broadcast = false;
	info.psn_online_id = NULL;
	size_t account_size = sizeof(info.psn_account_id);
	if(chiaki_base64_decode(account_b64, strlen(account_b64), info.psn_account_id, &account_size) != CHIAKI_ERR_SUCCESS
		|| account_size != CHIAKI_PSN_ACCOUNT_ID_SIZE)
	{
		status("ERROR BAD_ACCOUNT_ID");
		return 1;
	}
	info.pin = (uint32_t)strtoul(pin_text, NULL, 10);
	if(strlen(pin_text) != 8)
	{
		status("ERROR BAD_PIN");
		return 1;
	}

	PairState state = { 0 };
	state.done = CreateEventW(NULL, TRUE, FALSE, NULL);
	ChiakiRegist regist;
	if(chiaki_regist_start(&regist, &bridge.log, &info, regist_cb, &state) != CHIAKI_ERR_SUCCESS)
	{
		status("ERROR PAIR_START_FAILED");
		return 1;
	}
	WaitForSingleObject(state.done, 30000);
	chiaki_regist_stop(&regist);
	chiaki_regist_fini(&regist);
	CloseHandle(state.done);

	if(!state.success)
	{
		status("ERROR PAIR_FAILED check the PIN (it expires quickly), the Account-ID and that the PS5 is on");
		return 10;
	}
	if(!host_keys_save(keys_file, &state.keys))
	{
		status("ERROR KEYS_SAVE_FAILED");
		return 11;
	}
	status("PAIRED %s", state.keys.nickname);
	return 0;
}

// ---------------------------------------------------------------- streaming

static int run_session(int argc, char **argv)
{
	const char *host = arg_value(argc, argv, "--host", "192.168.1.163");
	const char *keys_file = arg_value(argc, argv, "--keys", NULL);
	const char *hw = arg_value(argc, argv, "--hw", NULL);
	int timeout_s = atoi(arg_value(argc, argv, "--timeout", "30"));
	int fps = atoi(arg_value(argc, argv, "--fps", "15"));
	bridge.out_path = arg_value(argc, argv, "--out", "frame.bmp");
	bridge.skip_frames = atoi(arg_value(argc, argv, "--skip", "60"));
	bridge.min_frame_interval_ms = fps > 0 ? (ULONGLONG)(1000 / fps) : 0;

	HostKeys keys;
	char key_error[256];
	if(!host_keys_load(keys_file, arg_value(argc, argv, "--nickname", NULL), &keys, key_error, sizeof(key_error)))
	{
		status("ERROR NOT_PAIRED %s", key_error);
		return 3;
	}
	status("CONNECTING %s %s", keys.nickname, host);

	if(bridge.mode == MODE_STREAM && !(bridge.shm = frame_shm_create()))
	{
		status("ERROR SHARED_MEMORY");
		return 4;
	}

	ChiakiConnectInfo info;
	memset(&info, 0, sizeof(info));
	info.ps5 = chiaki_target_is_ps5((ChiakiTarget)keys.target);
	info.host = host;
	memcpy(info.regist_key, keys.regist_key, sizeof(info.regist_key));
	memcpy(info.morning, keys.morning, sizeof(info.morning));
	chiaki_connect_video_profile_preset(&info.video_profile, resolution_preset(arg_value(argc, argv, "--res", "720")),
		CHIAKI_VIDEO_FPS_PRESET_30);
	// A higher bitrate and HEVC keep thin subtitle letters sharp (H.264 at the preset 15 Mbps smears them in busy
	// scenes); 0 keeps the preset.
	int bitrate = atoi(arg_value(argc, argv, "--bitrate", "0"));
	if(bitrate > 0)
		info.video_profile.bitrate = (unsigned int)bitrate;
	const char *codec = arg_value(argc, argv, "--codec", "h264");
	info.video_profile.codec = info.ps5 && strcmp(codec, "h265") == 0 ? CHIAKI_CODEC_H265 : CHIAKI_CODEC_H264;
	info.video_profile_auto_downgrade = true;
	info.audio_video_disabled = CHIAKI_AUDIO_DISABLED;
	info.packet_loss_max = 0.05;
	info.enable_idr_on_fec_failure = true;

	if(chiaki_ffmpeg_decoder_init(&bridge.decoder, &bridge.log, info.video_profile.codec, info.video_profile.max_fps,
		hw, NULL, frame_available_cb, &bridge) != CHIAKI_ERR_SUCCESS)
	{
		status("ERROR DECODER_INIT");
		return 5;
	}

	ChiakiSession session;
	if(chiaki_session_init(&session, &info, &bridge.log) != CHIAKI_ERR_SUCCESS)
	{
		status("ERROR SESSION_INIT");
		chiaki_ffmpeg_decoder_fini(&bridge.decoder);
		return 6;
	}
	chiaki_session_set_event_cb(&session, event_cb, &bridge);
	chiaki_session_set_video_sample_cb(&session, chiaki_ffmpeg_decoder_video_sample_cb, &bridge.decoder);
	if(chiaki_session_start(&session) != CHIAKI_ERR_SUCCESS)
	{
		status("ERROR SESSION_START");
		chiaki_session_fini(&session);
		chiaki_ffmpeg_decoder_fini(&bridge.decoder);
		return 6;
	}

	if(bridge.mode == MODE_STREAM)
	{
		CreateThread(NULL, 0, stdin_watch, NULL, 0, NULL);
		while(!atomic_load(&bridge.quit))
			Sleep(100);
	}
	else
	{
		ULONGLONG deadline = GetTickCount64() + (ULONGLONG)timeout_s * 1000;
		while(!atomic_load(&bridge.frame_saved) && !atomic_load(&bridge.quit) && GetTickCount64() < deadline)
			Sleep(100);
		if(!atomic_load(&bridge.frame_saved))
			atomic_store(&bridge.quit_code, 7);
	}

	chiaki_session_stop(&session);
	chiaki_session_join(&session);
	chiaki_session_fini(&session);
	chiaki_ffmpeg_decoder_fini(&bridge.decoder);
	frame_shm_destroy(bridge.shm);
	status("STOPPED");
	return atomic_load(&bridge.quit_code);
}

int main(int argc, char **argv)
{
	const char *mode = argc > 1 ? argv[1] : "";
	uint32_t log_mask = arg_value(argc, argv, "--verbose", NULL) ? CHIAKI_LOG_ALL
		: (CHIAKI_LOG_INFO | CHIAKI_LOG_WARNING | CHIAKI_LOG_ERROR);
	chiaki_log_init(&bridge.log, log_mask, log_cb, NULL);
	if(chiaki_lib_init() != CHIAKI_ERR_SUCCESS)
	{
		status("ERROR LIB_INIT");
		return 2;
	}

	if(strcmp(mode, "pair") == 0)
		return run_pair(argc, argv);
	if(strcmp(mode, "stream") == 0)
		bridge.mode = MODE_STREAM;
	else if(strcmp(mode, "snapshot") == 0)
		bridge.mode = MODE_SNAPSHOT;
	else
	{
		fprintf(stderr, "usage: ps5bridge pair|stream|snapshot [options] (see source header)\n");
		return 1;
	}
	return run_session(argc, argv);
}
