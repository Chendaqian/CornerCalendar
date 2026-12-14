#include "ClockXamlPolicy.h"

namespace
{
	constexpr ClockMonitorFormat system = { L"A", 0 };
	constexpr ClockMonitorFormat custom = { L"B", 1 };
	constexpr ClockMonitorFormat hidden = { L"C", 2 };
	constexpr ClockMonitorFormat systemHidden[] = { system, hidden };
	constexpr ClockMonitorFormat bothHidden[] = { hidden, hidden };
	constexpr ClockMonitorFormat mixed[] = { custom, system };
	constexpr ClockMonitorFormat bothCustom[] = { custom, custom };

	static_assert(!AllCustom(systemHidden, 2));
	static_assert(!AllCustom(bothHidden, 2));
	static_assert(!AllCustom(mixed, 2));
	static_assert(AllCustom(bothCustom, 2));

	constexpr bool TestPartialUpdate()
	{
		ClockDispatchResult result;
		if (result.Complete(false) || !result.Complete(true))
			return false;
		result.Record(true);
		if (!result.Complete(false))
			return false;
		result.Record(false);
		result.Record(true);

		return !result.Complete(false);
	}

	static_assert(TestPartialUpdate());

	constexpr bool TestFallback()
	{
		ClockXamlPolicy policy;
		for (int i = 0; i < 4; ++i)
			if (policy.ShouldFallback(false, false, i))
				return false;
		if (policy.ShouldFallback(true, false, 1000) || policy.ShouldFallback(true, false, 2000))
			return false;
		if (policy.ShouldFallback(true, true, 3000))
			return false;
		if (policy.ShouldFallback(true, false, 4000) || policy.ShouldFallback(true, false, 5000))
			return false;
		if (!policy.ShouldFallback(true, false, 6000) || policy.CanTry(true, 65999) || !policy.CanTry(true, 66000))
			return false;

		return policy.CanTry(false, 7000) && policy.CanTry(true, 8000);
	}

	static_assert(TestFallback());
}
