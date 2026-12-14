#pragma once
#include "ClockTextShared.h"

// 格式化调用没有显示器信息，只有所有屏幕都自定义时才允许全局替换。
constexpr bool AllCustom(const ClockMonitorFormat* monitors, LONG count)
{
	if (count <= 0 || count > CLOCKTAP_MAX_MONITORS)
		return false;
	for (LONG i = 0; i < count; ++i)
		if (monitors[i].mode != 1)
			return false;

	return true;
}

struct ClockDispatchResult
{
	bool found = false;
	bool success = true;

	constexpr void Record(bool updated)
	{
		found = true;
		success = success && updated;
	}

	constexpr bool Complete(bool restore) const
	{
		return success && (restore || found);
	}
};

struct ClockXamlPolicy
{
	int misses = 0;
	ULONGLONG retryAt = 0;

	constexpr bool CanTry(bool allCustom, ULONGLONG now)
	{
		if (!allCustom)
		{
			misses = 0;
			retryAt = 0;
		}

		return now >= retryAt;
	}

	constexpr bool ShouldFallback(bool allCustom, bool success, ULONGLONG now)
	{
		if (!allCustom || success)
		{
			misses = 0;
			return false;
		}
		if (++misses < 3)
			return false;
		misses = 0;
		retryAt = now + 60000;

		return true;
	}
};
