// 任务栏时钟文本共享内存布局：宿主进程（CornerCalendar）写入，注入到 explorer 的 ClockTap.dll 读出。
// 字段顺序、类型与 C# 端 TaskbarClockTextBuffer 必须完全一致。
#pragma once

#include <windows.h>
#include <cstddef>

#define CLOCKTAP_MAPPING_NAME L"Local\\CornerCalendar.ClockTap"
#define CLOCKTAP_LINE_CAPACITY 128
#define CLOCKTAP_FONT_CAPACITY 64

#define CLOCKTAP_MAX_MONITORS 64
struct ClockMonitorFormat
{
	WCHAR deviceName[32];
	LONG mode; // 0 = 系统，1 = 自定义，2 = 隐藏。
};

#pragma pack(push, 4)
struct ClockTapShared
{
	// 序列锁：写入前为奇数、写完后为偶数；读出前后不一致说明正在写入，本次跳过。
	volatile LONG version;
	// 0 = 不接管（恢复系统原样），1 = 使用自定义文本。
	LONG enabled;
	// 字号（DIP），系统默认约 12。
	LONG fontSize;
	// 0 = 右对齐，1 = 居中，2 = 左对齐。
	LONG textAlign;
	// 前景色，0x00BBGGRR（COLORREF）；0 表示按系统主题自动取色。
	LONG textColor;
	// 是否显示（0 时隐藏我们自己的元素，不折叠系统元素）。
	LONG visible;
	WCHAR fontFamily[CLOCKTAP_FONT_CAPACITY];
	WCHAR timeLine[CLOCKTAP_LINE_CAPACITY];
	WCHAR dateLine[CLOCKTAP_LINE_CAPACITY];
	LONG monitorCount;
	ClockMonitorFormat monitors[CLOCKTAP_MAX_MONITORS];
	// 只有整分格式化钩子需要提前读取下一分钟。保留原有字段偏移。
	WCHAR fallbackTime[CLOCKTAP_LINE_CAPACITY];
	WCHAR fallbackDate[CLOCKTAP_LINE_CAPACITY];
};
#pragma pack(pop)

static_assert(offsetof(ClockTapShared, fallbackTime) == 5020 && offsetof(ClockTapShared, fallbackDate) == 5276);
static_assert(sizeof(ClockTapShared) == 4 * 6 + 2 * (CLOCKTAP_FONT_CAPACITY + CLOCKTAP_LINE_CAPACITY * 4) + 4 + sizeof(ClockMonitorFormat) * CLOCKTAP_MAX_MONITORS,
	"共享内存布局必须与 C# 端一致");
