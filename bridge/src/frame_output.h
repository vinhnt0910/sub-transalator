// Converts decoded FFmpeg frames to 32-bit BGRA and writes them out (BMP file or shared memory).
#ifndef PS5BRIDGE_FRAME_OUTPUT_H
#define PS5BRIDGE_FRAME_OUTPUT_H

#include <stdbool.h>
#include <stdint.h>
#include <libavutil/frame.h>

// Saves `frame` as a 32-bit top-down BMP file. Handles software and hardware (GPU) frames.
bool frame_output_save_bmp(const AVFrame *frame, const char *path);

// Shared memory read by the C# app. Layout: FrameShmHeader, then BGRA pixels (top-down, stride = width * 4).
// Writer protocol (seqlock): sequence becomes odd while pixels are written, even when the frame is complete.
#define FRAME_SHM_NAME L"Local\\Ps5SubTranslatorFrame"
#define FRAME_SHM_MAGIC 0x46355350u // "PS5F"
#define FRAME_SHM_MAX_WIDTH 1920
#define FRAME_SHM_MAX_HEIGHT 1080
#define FRAME_SHM_HEADER_SIZE 64

typedef struct frame_shm_header_t
{
	uint32_t magic;
	uint32_t version;
	volatile int64_t sequence;
	uint32_t width;
	uint32_t height;
	uint32_t stride;
	uint32_t reserved;
	uint64_t frame_index;
	int64_t timestamp_ms;
} FrameShmHeader;

typedef struct frame_shm_t FrameShm;

// Creates (or opens) the named shared memory. Returns NULL on failure.
FrameShm *frame_shm_create(void);

// Converts `frame` to BGRA straight into shared memory. Returns false when the frame cannot be converted.
bool frame_shm_write(FrameShm *shm, const AVFrame *frame);

void frame_shm_destroy(FrameShm *shm);

#endif
