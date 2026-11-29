#include "frame_output.h"

#include <libavutil/hwcontext.h>
#include <libavutil/imgutils.h>
#include <libswscale/swscale.h>

#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <windows.h>

#pragma pack(push, 1)
typedef struct bmp_header_t
{
	uint16_t type;
	uint32_t file_size;
	uint32_t reserved;
	uint32_t data_offset;
	uint32_t info_size;
	int32_t width;
	int32_t height;
	uint16_t planes;
	uint16_t bit_count;
	uint32_t compression;
	uint32_t image_size;
	int32_t x_ppm;
	int32_t y_ppm;
	uint32_t colors_used;
	uint32_t colors_important;
} BmpHeader;
#pragma pack(pop)

// Copies a GPU frame to system memory; returns the frame to read from (the input itself for CPU frames).
static const AVFrame *to_cpu_frame(const AVFrame *frame, AVFrame **owned)
{
	*owned = NULL;
	if(!frame->hw_frames_ctx)
		return frame;
	AVFrame *cpu = av_frame_alloc();
	if(!cpu || av_hwframe_transfer_data(cpu, frame, 0) < 0)
	{
		av_frame_free(&cpu);
		return NULL;
	}
	*owned = cpu;
	return cpu;
}

bool frame_output_save_bmp(const AVFrame *frame, const char *path)
{
	AVFrame *owned;
	const AVFrame *src = to_cpu_frame(frame, &owned);
	if(!src)
		return false;

	int w = src->width, h = src->height;
	struct SwsContext *sws = sws_getContext(w, h, (enum AVPixelFormat)src->format, w, h, AV_PIX_FMT_BGRA,
		SWS_BILINEAR, NULL, NULL, NULL);
	uint8_t *pixels = malloc((size_t)w * h * 4);
	bool ok = false;
	if(sws && pixels)
	{
		uint8_t *dst[4] = { pixels, NULL, NULL, NULL };
		int dst_stride[4] = { w * 4, 0, 0, 0 };
		sws_scale(sws, (const uint8_t *const *)src->data, src->linesize, 0, h, dst, dst_stride);

		BmpHeader header = { 0 };
		header.type = 0x4D42; // "BM"
		header.data_offset = sizeof(BmpHeader);
		header.info_size = 40;
		header.width = w;
		header.height = -h; // negative = top-down rows
		header.planes = 1;
		header.bit_count = 32;
		header.image_size = (uint32_t)w * h * 4;
		header.file_size = header.data_offset + header.image_size;

		FILE *f = fopen(path, "wb");
		if(f)
		{
			ok = fwrite(&header, sizeof(header), 1, f) == 1 && fwrite(pixels, header.image_size, 1, f) == 1;
			fclose(f);
		}
	}

	free(pixels);
	sws_freeContext(sws);
	av_frame_free(&owned);
	return ok;
}

struct frame_shm_t
{
	HANDLE mapping;
	uint8_t *view;
	struct SwsContext *sws; // reused between frames of the same size/format
	uint64_t frame_index;
};

FrameShm *frame_shm_create(void)
{
	const DWORD size = FRAME_SHM_HEADER_SIZE + FRAME_SHM_MAX_WIDTH * FRAME_SHM_MAX_HEIGHT * 4;
	FrameShm *shm = calloc(1, sizeof(FrameShm));
	if(!shm)
		return NULL;
	shm->mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, size, FRAME_SHM_NAME);
	if(!shm->mapping)
	{
		free(shm);
		return NULL;
	}
	shm->view = MapViewOfFile(shm->mapping, FILE_MAP_ALL_ACCESS, 0, 0, size);
	if(!shm->view)
	{
		CloseHandle(shm->mapping);
		free(shm);
		return NULL;
	}
	FrameShmHeader *header = (FrameShmHeader *)shm->view;
	memset(header, 0, sizeof(*header));
	header->magic = FRAME_SHM_MAGIC;
	header->version = 1;
	return shm;
}

bool frame_shm_write(FrameShm *shm, const AVFrame *frame)
{
	AVFrame *owned;
	const AVFrame *src = to_cpu_frame(frame, &owned);
	if(!src)
		return false;

	// Scale down anything larger than the shared buffer (keeps aspect ratio).
	int w = src->width, h = src->height;
	if(w > FRAME_SHM_MAX_WIDTH || h > FRAME_SHM_MAX_HEIGHT)
	{
		double scale = w * FRAME_SHM_MAX_HEIGHT > h * FRAME_SHM_MAX_WIDTH
			? (double)FRAME_SHM_MAX_WIDTH / w : (double)FRAME_SHM_MAX_HEIGHT / h;
		w = (int)(w * scale) & ~1;
		h = (int)(h * scale) & ~1;
	}

	shm->sws = sws_getCachedContext(shm->sws, src->width, src->height, (enum AVPixelFormat)src->format,
		w, h, AV_PIX_FMT_BGRA, SWS_BILINEAR, NULL, NULL, NULL);
	if(!shm->sws)
	{
		av_frame_free(&owned);
		return false;
	}

	FrameShmHeader *header = (FrameShmHeader *)shm->view;
	uint8_t *pixels = shm->view + FRAME_SHM_HEADER_SIZE;
	InterlockedIncrement64((volatile LONG64 *)&header->sequence); // odd: writing
	uint8_t *dst[4] = { pixels, NULL, NULL, NULL };
	int dst_stride[4] = { w * 4, 0, 0, 0 };
	sws_scale(shm->sws, (const uint8_t *const *)src->data, src->linesize, 0, src->height, dst, dst_stride);
	header->width = (uint32_t)w;
	header->height = (uint32_t)h;
	header->stride = (uint32_t)w * 4;
	header->frame_index = ++shm->frame_index;
	header->timestamp_ms = (int64_t)GetTickCount64();
	InterlockedIncrement64((volatile LONG64 *)&header->sequence); // even: complete

	av_frame_free(&owned);
	return true;
}

void frame_shm_destroy(FrameShm *shm)
{
	if(!shm)
		return;
	sws_freeContext(shm->sws);
	UnmapViewOfFile(shm->view);
	CloseHandle(shm->mapping);
	free(shm);
}
