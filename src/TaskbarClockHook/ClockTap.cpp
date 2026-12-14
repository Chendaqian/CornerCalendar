// 任务栏时钟文本接管：在 explorer 进程内实现两套路径。
//   Windows 11：优先直写原生 XAML 时钟，全部自定义时可回退到系统格式化钩子；
//   Windows 10：子类化 TrayClockWClass，在 WM_PAINT 中按同一份共享内存自绘两行。
//
// 关键点（来自对 Windows 11 26300 的实测）：
//   - 可见的时钟文本由 SystemTray.dll 调用 GetTimeFormatEx(fmt=nullptr, flags=0x2/0x6)
//     和 GetDateFormatEx(fmt=nullptr, flags=0x41) 生成，调用者是 SystemTray.dll。
//   - 全部显示器自定义且直写不可用时替换这两个调用的返回值；按屏设置通过原生 XAML 时钟文本和可见性实现，
//     关闭或退出时撤销属性回调并恢复文本、绑定和可见性，不创建额外窗口或元素。
//   - 转发入口传递原始调用地址，用模块归属识别 SystemTray.dll，不依赖具体函数偏移。
#include <windows.h>
#include <psapi.h>
#include <intrin.h>
#include <stdio.h>
#include <stdlib.h>
#include <memory>
#include <string>
#include <vector>
#include <dbghelp.h>
#include <unknwn.h>
#undef GetCurrentTime
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Data.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include "ClockXamlPolicy.h"
#pragma comment(lib, "windowsapp.lib")
#pragma comment(lib, "dbghelp.lib")

#define CLOCKTAP_MAX_PATCHES 512
#define CLOCKTAP_MAX_CLOCKS 8
#define CLOCKTAP_CLOCK_TIMER 0xCC01
// 安装/卸载交给时钟窗口自身处理：SetTimer、KillTimer 与恢复窗口过程都必须在窗口所属线程执行，
// 从注入线程直接调用只会把 WM_TIMER 投递到注入线程的队列，时钟永远不会刷新。
#define CLOCKTAP_MSG_INSTALL (WM_APP + 0x51)
#define CLOCKTAP_MSG_UNINSTALL (WM_APP + 0x52)
#define CLOCKTAP_WINDOWS11_BUILD 22000

namespace
{
	typedef int (WINAPI* PFN_GET_TIME_FORMAT_EX)(LPCWSTR, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int);
	typedef int (WINAPI* PFN_GET_DATE_FORMAT_EX)(LPCWSTR, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int, LPCWSTR);

	struct IatPatch
	{
		ULONG_PTR* slot;
		ULONG_PTR original;
	};

	// 独立的 x64 入口跳板在卸载后继续转发到系统函数，容纳已经读到旧入口的线程。
	struct CallbackRelay
	{
		void* target;
		volatile LONG active;
		RUNTIME_FUNCTION unwind;
		BYTE unwindInfo[8];
		BYTE* entry;
		CallbackRelay* next;
	};

	CallbackRelay* g_relays;

	CallbackRelay* CreateRelay(void* callback, int argumentCount, bool forwardCaller = false)
	{
		BYTE* allocation = static_cast<BYTE*>(VirtualAlloc(nullptr, 8192, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
		if (!allocation)
			return nullptr;
		CallbackRelay* relay = reinterpret_cast<CallbackRelay*>(allocation + 4096);
		relay->target = callback;
		relay->entry = allocation;
		BYTE* code = allocation;
		// x64 ABI：72 字节栈帧，包含 shadow space、栈参数并保持 16 字节对齐。
		const BYTE prologue[] = { 0x48, 0x83, 0xEC, 0x48, 0x49, 0xBB };
		memcpy(code, prologue, sizeof(prologue));
		code += sizeof(prologue);
		memcpy(code, &relay, sizeof(relay));
		code += sizeof(relay);
		const BYTE increment[] = { 0xF0, 0x41, 0xFF, 0x43, 0x08 };
		memcpy(code, increment, sizeof(increment));
		code += sizeof(increment);
		for (int index = 4; index < argumentCount; ++index)
		{
			const BYTE load[] = { 0x48, 0x8B, 0x84, 0x24 };
			memcpy(code, load, sizeof(load));
			code += sizeof(load);
			DWORD offset = 0x48 + 8 + index * 8;
			memcpy(code, &offset, sizeof(offset));
			code += sizeof(offset);
			const BYTE store[] = { 0x48, 0x89, 0x44, 0x24, static_cast<BYTE>(index * 8) };
			memcpy(code, store, sizeof(store));
			code += sizeof(store);
		}
		// 原始返回地址位于转发入口的栈帧之上，作为额外参数传给格式化钩子。
		// RtlCaptureStackBackTrace 在部分系统上会停止于动态代码，不能据此识别调用方。
		if (forwardCaller)
		{
			const BYTE caller[] = { 0x48, 0x8B, 0x44, 0x24, 0x48,
				0x48, 0x89, 0x44, 0x24, static_cast<BYTE>(argumentCount * 8) };
			memcpy(code, caller, sizeof(caller));
			code += sizeof(caller);
		}
		const BYTE call[] = { 0x41, 0xFF, 0x13, 0x49, 0xBB };
		memcpy(code, call, sizeof(call));
		code += sizeof(call);
		memcpy(code, &relay, sizeof(relay));
		code += sizeof(relay);
		const BYTE epilogue[] = { 0xF0, 0x41, 0xFF, 0x4B, 0x08, 0x48, 0x83, 0xC4, 0x48, 0xC3 };
		memcpy(code, epilogue, sizeof(epilogue));
		code += sizeof(epilogue);
		const BYTE unwind[] = { 1, 4, 1, 0, 4, 0x82, 0, 0 }; // UWOP_ALLOC_SMALL，72 字节
		memcpy(relay->unwindInfo, unwind, sizeof(unwind));
		relay->unwind.BeginAddress = 0;
		relay->unwind.EndAddress = static_cast<DWORD>(code - allocation);
		relay->unwind.UnwindData = static_cast<DWORD>(reinterpret_cast<BYTE*>(relay->unwindInfo) - allocation);
		// 供撤销后的临时消息钩子安全返回零。
		allocation[256] = 0x31;
		allocation[257] = 0xC0;
		allocation[258] = 0xC3;
		DWORD protect = 0;
		if (!VirtualProtect(allocation, 4096, PAGE_EXECUTE_READ, &protect))
		{
			VirtualFree(allocation, 0, MEM_RELEASE);
			return nullptr;
		}
		FlushInstructionCache(GetCurrentProcess(), allocation, 4096);
		if (!RtlAddFunctionTable(&relay->unwind, 1, reinterpret_cast<DWORD64>(allocation)))
		{
			VirtualFree(allocation, 0, MEM_RELEASE);
			return nullptr;
		}

		relay->next = g_relays;
		g_relays = relay;

		return relay;
	}

	CallbackRelay* g_timeRelay;
	CallbackRelay* g_dateRelay;
	volatile LONG g_stop;
	HMODULE g_module;
	ClockTapShared* g_shared;
	PFN_GET_TIME_FORMAT_EX g_timeFormat;
	PFN_GET_DATE_FORMAT_EX g_dateFormat;
	IatPatch g_patches[CLOCKTAP_MAX_PATCHES];
	volatile LONG g_patchCount;
	volatile LONG g_installed;
	LONG g_lastVersion;
	ULONGLONG g_lastChange;
	HANDLE g_section;
	SRWLOCK g_mapLock = SRWLOCK_INIT;
	volatile LONG g_isWindows11;
	volatile LONG g_perMonitorXaml;

	// Win10：explorer 里的 TrayClockWClass 子窗口。DLL 注入后子类化这些窗口，WM_PAINT 自绘两行文本。
	struct LegacyClock
	{
		HWND hwnd;
		CallbackRelay* relay;
		WNDPROC oldProc;
		int originalWidth;
		int currentWidth;
		int fontSize;
		UINT dpi;
		WCHAR fontFamily[CLOCKTAP_FONT_CAPACITY];
		HFONT timeFont;
		HFONT dateFont;
		volatile LONG active;
		volatile LONG timerInstalled;
		bool hidden;
		bool originallyVisible;
	};

	LegacyClock g_clocks[CLOCKTAP_MAX_CLOCKS];
	volatile LONG g_clockCount;
	SRWLOCK g_clockLock = SRWLOCK_INIT;
	// 安装/卸载互斥：注入线程每 3 秒重扫任务栏，宿主线程可能同时在卸载，槽位复用必须串行化。
	SRWLOCK g_clockOpsLock = SRWLOCK_INIT;

	struct ClockOpsGuard
	{
		ClockOpsGuard() { AcquireSRWLockExclusive(&g_clockOpsLock); }
		~ClockOpsGuard() { ReleaseSRWLockExclusive(&g_clockOpsLock); }
		ClockOpsGuard(const ClockOpsGuard&) = delete;
		ClockOpsGuard& operator=(const ClockOpsGuard&) = delete;
	};

	void Log(const wchar_t* format, ...)
	{
		static int enabled = -1;
		if (enabled < 0)
		{
			wchar_t value[16] = {};
			DWORD length = GetEnvironmentVariableW(L"CC_CLOCKTAP_DEBUG", value, _countof(value));
			enabled = (length > 0 && value[0] == L'1') ? 1 : 0;
		}
		if (enabled == 0)
			return;

		wchar_t buffer[1024] = {};
		va_list args;
		va_start(args, format);
		_vsnwprintf_s(buffer, _countof(buffer), _TRUNCATE, format, args);
		va_end(args);

		wchar_t path[MAX_PATH] = {};
		DWORD length = GetTempPathW(MAX_PATH, path);
		if (length == 0 || length >= MAX_PATH)
			return;
		wcscat_s(path, L"cc-clocktap.log");

		HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
		if (file == INVALID_HANDLE_VALUE)
			return;
		DWORD written = 0;
		SYSTEMTIME now;
		GetLocalTime(&now);
		wchar_t line[1200] = {};
		_snwprintf_s(line, _countof(line), _TRUNCATE, L"%02u:%02u:%02u %s\r\n", now.wHour, now.wMinute, now.wSecond, buffer);
		WriteFile(file, line, (DWORD)(wcslen(line) * sizeof(wchar_t)), &written, nullptr);
		CloseHandle(file);
	}

	bool CallerIsSystemTray(const void* caller)
	{
		HMODULE module = nullptr;
		HMODULE tray = GetModuleHandleW(L"SystemTray.dll");

		return tray && GetModuleHandleExW(
			GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
			reinterpret_cast<LPCWSTR>(caller), &module) && module == tray;
	}

	struct SharedSnapshot
	{
		bool usable;
		bool enabled;
		bool visible;
		int fontSize;
		int textAlign;
		int textColor;
		WCHAR fontFamily[CLOCKTAP_FONT_CAPACITY];
		WCHAR timeLine[CLOCKTAP_LINE_CAPACITY];
		WCHAR dateLine[CLOCKTAP_LINE_CAPACITY];
		LONG monitorCount;
		ClockMonitorFormat monitors[CLOCKTAP_MAX_MONITORS];
	};

	// 读取共享内存：定长字符串；version 为序列锁，读写期间版本变化就放弃本次接管。
	bool ReadSharedSnapshot(SharedSnapshot& snapshot, bool fallback = false)
	{
		snapshot = {};

		AcquireSRWLockShared(&g_mapLock);
		ClockTapShared* shared = g_shared;
		if (!shared)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}
		LONG version = shared->version;
		if ((version & 1) != 0)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}
		MemoryBarrier();
		snapshot.enabled = shared->enabled != 0;
		snapshot.visible = shared->visible != 0;
		snapshot.fontSize = shared->fontSize;
		snapshot.textAlign = shared->textAlign;
		snapshot.textColor = shared->textColor;
		snapshot.monitorCount = shared->monitorCount;
		memcpy(snapshot.monitors, shared->monitors, sizeof(snapshot.monitors));
		wcsncpy_s(snapshot.fontFamily, _countof(snapshot.fontFamily), shared->fontFamily, _TRUNCATE);
		const bool useFallback = fallback && shared->fallbackTime[0] != L'\0';
		wcsncpy_s(snapshot.timeLine, _countof(snapshot.timeLine), useFallback ? shared->fallbackTime : shared->timeLine, _TRUNCATE);
		wcsncpy_s(snapshot.dateLine, _countof(snapshot.dateLine), useFallback ? shared->fallbackDate : shared->dateLine, _TRUNCATE);
		MemoryBarrier();
		if (shared->version != version)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}

		// 宿主每秒都会发布一次，version 必然变化；长时间不变说明宿主已退出或卡死，交还系统原生文本。
		ULONGLONG now = GetTickCount64();
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = now;
		}
		else if (g_lastChange != 0 && now - g_lastChange > 5000)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}

		bool usable = snapshot.enabled && snapshot.timeLine[0] != L'\0';
		ReleaseSRWLockShared(&g_mapLock);
		snapshot.usable = usable;
		return usable;
	}

	LONG MonitorFormat(HWND window, const SharedSnapshot& snapshot)
	{
		MONITORINFOEXW info = {};
		info.cbSize = sizeof(info);
		if (!GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &info))
			return 1;
		for (LONG i = 0; i < snapshot.monitorCount && i < CLOCKTAP_MAX_MONITORS; ++i)
			if (_wcsnicmp(info.szDevice, snapshot.monitors[i].deviceName, 32) == 0)
				return snapshot.monitors[i].mode;

		return 1;
	}

	bool UseCustomFormat(HWND window, const SharedSnapshot& snapshot)
	{
		return MonitorFormat(window, snapshot) == 1;
	}

	bool ReadSharedLine(wchar_t* timeLine, size_t timeCapacity, wchar_t* dateLine, size_t dateCapacity)
	{
		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot, true) || !AllCustom(snapshot.monitors, snapshot.monitorCount))
			return false;

		wcsncpy_s(timeLine, timeCapacity, snapshot.timeLine, _TRUNCATE);
		wcsncpy_s(dateLine, dateCapacity, snapshot.dateLine, _TRUNCATE);
		return true;
	}

	int WriteOut(const wchar_t* text, LPWSTR out, int capacity)
	{
		int length = (int)wcslen(text);
		int required = length + 1;
		if (!out || capacity <= 0)
			return required; // 查询所需字符数（含结尾 NUL）

		if (capacity < required)
		{
			SetLastError(ERROR_INSUFFICIENT_BUFFER);
			return 0;
		}

		memcpy(out, text, (size_t)required * sizeof(wchar_t));
		return required;
	}

	int WINAPI HookGetTimeFormatEx(LPCWSTR locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity, const void* caller)
	{
		__try
		{
			if (!g_perMonitorXaml && format == nullptr && CallerIsSystemTray(caller))
			{
				wchar_t timeLine[CLOCKTAP_LINE_CAPACITY] = {};
				wchar_t dateLine[CLOCKTAP_LINE_CAPACITY] = {};
				if (ReadSharedLine(timeLine, _countof(timeLine), dateLine, _countof(dateLine)))
				{
					Log(L"GTF-SUB flags=0x%X text=%s", flags, timeLine);
					return WriteOut(timeLine, out, capacity);
				}
			}
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"GTF-EX 0x%X", GetExceptionCode());
		}
		return g_timeFormat(locale, flags, time, format, out, capacity);
	}

	int WINAPI HookGetDateFormatEx(LPCWSTR locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity, LPCWSTR calendar, const void* caller)
	{
		__try
		{
			// 0x41 = DATE_SHORTDATE | DATE_AUTOLAYOUT，正是任务栏时钟第二行；长日期（0x42，悬停提示等）保持系统行为。
			if (!g_perMonitorXaml && format == nullptr && flags == 0x41 && CallerIsSystemTray(caller))
			{
				wchar_t timeLine[CLOCKTAP_LINE_CAPACITY] = {};
				wchar_t dateLine[CLOCKTAP_LINE_CAPACITY] = {};
				if (ReadSharedLine(timeLine, _countof(timeLine), dateLine, _countof(dateLine)) && dateLine[0] != L'\0')
				{
					Log(L"GDF-SUB flags=0x%X text=%s", flags, dateLine);
					return WriteOut(dateLine, out, capacity);
				}
			}
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"GDF-EX 0x%X", GetExceptionCode());
		}
		return g_dateFormat(locale, flags, time, format, out, capacity, calendar);
	}

	void PatchModule(HMODULE module)
	{
		BYTE* base = reinterpret_cast<BYTE*>(module);
		IMAGE_DOS_HEADER* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
		if (dos->e_magic != IMAGE_DOS_SIGNATURE)
			return;
		IMAGE_NT_HEADERS* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
		if (nt->Signature != IMAGE_NT_SIGNATURE)
			return;
		IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
		if (directory.VirtualAddress == 0)
			return;

		IMAGE_IMPORT_DESCRIPTOR* descriptor = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress);
		for (; descriptor->Name != 0; ++descriptor)
		{
			if (descriptor->OriginalFirstThunk == 0)
				continue;
			IMAGE_THUNK_DATA* names = reinterpret_cast<IMAGE_THUNK_DATA*>(base + descriptor->OriginalFirstThunk);
			IMAGE_THUNK_DATA* thunks = reinterpret_cast<IMAGE_THUNK_DATA*>(base + descriptor->FirstThunk);
			for (; names->u1.AddressOfData != 0; ++names, ++thunks)
			{
				if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal))
					continue;
				IMAGE_IMPORT_BY_NAME* import = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names->u1.AddressOfData);
				const char* name = reinterpret_cast<const char*>(import->Name);
				ULONG_PTR hook = 0;
				if (strcmp(name, "GetTimeFormatEx") == 0)
					hook = reinterpret_cast<ULONG_PTR>(g_timeRelay->entry);
				else if (strcmp(name, "GetDateFormatEx") == 0)
					hook = reinterpret_cast<ULONG_PTR>(g_dateRelay->entry);
				if (hook == 0)
					continue;

				ULONG_PTR* slot = &thunks->u1.Function;
				if (*slot == hook)
					continue;

				DWORD protect = 0;
				if (!VirtualProtect(slot, sizeof(ULONG_PTR), PAGE_READWRITE, &protect))
					continue;
				LONG index = InterlockedIncrement(&g_patchCount) - 1;
				if (index < CLOCKTAP_MAX_PATCHES)
				{
					g_patches[index].slot = slot;
					g_patches[index].original = *slot;
					InterlockedExchangePointer(reinterpret_cast<void* volatile*>(slot), reinterpret_cast<void*>(hook));
				}
				else
				{
					InterlockedDecrement(&g_patchCount);
				}
				VirtualProtect(slot, sizeof(ULONG_PTR), protect, &protect);
			}
		}
	}

	void PatchModuleSafe(HMODULE module)
	{
		__try
		{
			PatchModule(module);
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"PATCH-FAIL module=%p code=0x%X", module, GetExceptionCode());
		}
	}

	void PatchAllModules()
	{
		HMODULE modules[512];
		DWORD needed = 0;
		if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
			return;
		DWORD count = needed / sizeof(HMODULE);
		if (count > _countof(modules))
			count = _countof(modules);
		for (DWORD i = 0; i < count; ++i)
		{
			if (modules[i] == nullptr)
				continue;

			PatchModuleSafe(modules[i]);
		}
	}

	void Uninstall()
	{
		if (InterlockedExchange(&g_installed, 0) == 0)
			return;
		LONG count = g_patchCount;
		for (LONG i = 0; i < count; ++i)
		{
			DWORD protect = 0;
			ULONG_PTR* slot = g_patches[i].slot;
			if (slot && VirtualProtect(slot, sizeof(ULONG_PTR), PAGE_READWRITE, &protect))
			{
				void* original = reinterpret_cast<void*>(g_patches[i].original);
				InterlockedCompareExchangePointer(reinterpret_cast<void* volatile*>(slot), original, g_timeRelay->entry);
				InterlockedCompareExchangePointer(reinterpret_cast<void* volatile*>(slot), original, g_dateRelay->entry);
				VirtualProtect(slot, sizeof(ULONG_PTR), protect, &protect);
			}
		}
		Log(L"UNINSTALL patches=%d", count);
	}

	// 宿主重启会新建同名共享内存，旧视图随之“冻结”；心跳超时后重新打开一次。
	bool RefreshMapping()
	{
		ULONGLONG now = GetTickCount64();
		if (g_shared != nullptr && g_lastChange != 0 && now - g_lastChange < 10000)
			return true;

		HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, CLOCKTAP_MAPPING_NAME);
		if (mapping == nullptr)
			return g_shared != nullptr;

		void* view = MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, sizeof(ClockTapShared));
		if (view == nullptr)
		{
			CloseHandle(mapping);
			return g_shared != nullptr;
		}

		AcquireSRWLockExclusive(&g_mapLock);
		if (g_shared != nullptr)
			UnmapViewOfFile(g_shared);
		if (g_section != nullptr)
			CloseHandle(g_section);
		g_section = mapping;
		g_shared = reinterpret_cast<ClockTapShared*>(view);

		// 重映射本身不代表宿主还活着：旧视图冻结时 version 不变，不能重置心跳，
		// 否则每 10 秒重新打开一次就会让旧文本永久续命。只有版本前进才算新心跳。
		LONG version = g_shared->version;
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = now;
		}
		ReleaseSRWLockExclusive(&g_mapLock);
		return true;
	}

	// ---------- Win10：子类化 TrayClockWClass 自绘 ----------

	bool IsWindows11OrGreater()
	{
		typedef LONG(WINAPI* PFN_RTLGETVERSION)(OSVERSIONINFOW*);
		HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
		if (!ntdll)
			return false;

		PFN_RTLGETVERSION getVersion =
			reinterpret_cast<PFN_RTLGETVERSION>(GetProcAddress(ntdll, "RtlGetVersion"));
		if (!getVersion)
			return false;

		OSVERSIONINFOW info = {};
		info.dwOSVersionInfoSize = sizeof(info);
		if (getVersion(&info) != 0)
			return false;

		return info.dwBuildNumber >= CLOCKTAP_WINDOWS11_BUILD;
	}

	int ClampInt(int value, int minimum, int maximum)
	{
		if (value < minimum)
			return minimum;
		if (value > maximum)
			return maximum;
		return value;
	}

	int ScaleForDpi(int value, UINT dpi)
	{
		return MulDiv(value, static_cast<int>(dpi), 96);
	}

	typedef UINT(WINAPI* PFN_GET_DPI_FOR_WINDOW)(HWND);

	UINT GetWindowDpiSafe(HWND hwnd)
	{
		static PFN_GET_DPI_FOR_WINDOW getDpiForWindow = nullptr;
		static bool resolved = false;
		if (!resolved)
		{
			HMODULE user32 = GetModuleHandleW(L"user32.dll");
			if (user32)
			{
				getDpiForWindow = reinterpret_cast<PFN_GET_DPI_FOR_WINDOW>(
					GetProcAddress(user32, "GetDpiForWindow"));
			}
			resolved = true;
		}

		if (getDpiForWindow)
		{
			UINT dpi = getDpiForWindow(hwnd);
			if (dpi != 0)
				return dpi;
		}

		HDC dc = GetDC(hwnd);
		if (!dc)
			return 96;
		int dpi = GetDeviceCaps(dc, LOGPIXELSX);
		ReleaseDC(hwnd, dc);
		return dpi > 0 ? static_cast<UINT>(dpi) : 96;
	}

	HFONT CreateClockFont(const wchar_t* face, int height, int weight)
	{
		LOGFONTW font = {};
		font.lfHeight = height;
		font.lfWeight = weight;
		font.lfCharSet = DEFAULT_CHARSET;
		font.lfQuality = CLEARTYPE_QUALITY;
		font.lfPitchAndFamily = DEFAULT_PITCH | FF_DONTCARE;
		wcsncpy_s(font.lfFaceName, LF_FACESIZE, face, _TRUNCATE);
		return CreateFontIndirectW(&font);
	}

	void DeleteClockFonts(LegacyClock* clock)
	{
		if (clock->timeFont)
		{
			DeleteObject(clock->timeFont);
			clock->timeFont = nullptr;
		}
		if (clock->dateFont)
		{
			DeleteObject(clock->dateFont);
			clock->dateFont = nullptr;
		}
	}

	void EnsureClockFonts(LegacyClock* clock, const SharedSnapshot& snapshot, UINT dpi)
	{
		wchar_t face[CLOCKTAP_FONT_CAPACITY] = {};
		wcsncpy_s(face, _countof(face), snapshot.fontFamily[0] != L'\0' ? snapshot.fontFamily : L"Segoe UI", _TRUNCATE);

		if (clock->timeFont && clock->dateFont
			&& clock->fontSize == snapshot.fontSize
			&& clock->dpi == dpi
			&& wcscmp(clock->fontFamily, face) == 0)
		{
			return;
		}

		DeleteClockFonts(clock);
		int timeHeight = ClampInt(snapshot.fontSize + 3, 10, 28);
		int dateHeight = ClampInt(snapshot.fontSize, 8, 24);
		clock->timeFont = CreateClockFont(face, -ScaleForDpi(timeHeight, dpi), FW_SEMIBOLD);
		clock->dateFont = CreateClockFont(face, -ScaleForDpi(dateHeight, dpi), FW_NORMAL);
		clock->fontSize = snapshot.fontSize;
		clock->dpi = dpi;
		wcsncpy_s(clock->fontFamily, _countof(clock->fontFamily), face, _TRUNCATE);
	}

	int MeasureLine(HDC dc, HFONT font, const wchar_t* text)
	{
		if (!dc || !font || !text || text[0] == L'\0')
			return 0;

		HGDIOBJ previous = SelectObject(dc, font);
		SIZE size = {};
		GetTextExtentPoint32W(dc, text, static_cast<int>(wcslen(text)), &size);
		if (previous)
			SelectObject(dc, previous);
		return size.cx;
	}

	LegacyClock* FindLegacyClock(HWND hwnd)
	{
		LegacyClock* found = nullptr;
		AcquireSRWLockShared(&g_clockLock);
		LONG count = g_clockCount;
		for (LONG index = 0; index < count; ++index)
		{
			if (g_clocks[index].active && g_clocks[index].hwnd == hwnd)
			{
				found = &g_clocks[index];
				break;
			}
		}
		ReleaseSRWLockShared(&g_clockLock);
		return found;
	}

	int GetClockWidth(LegacyClock* clock)
	{
		RECT rect = {};
		if (clock && clock->hwnd && GetWindowRect(clock->hwnd, &rect))
			return rect.right - rect.left;
		return clock ? clock->currentWidth : 0;
	}

	void ResizeClock(LegacyClock* clock, int width)
	{
		if (!clock || !clock->hwnd || width < 1)
			return;

		RECT rect = {};
		if (!GetWindowRect(clock->hwnd, &rect))
			return;

		HWND parent = GetParent(clock->hwnd);
		POINT points[2] = { {rect.left, rect.top}, {rect.right, rect.bottom} };
		if (parent)
			MapWindowPoints(HWND_DESKTOP, parent, points, 2);

		int height = points[1].y - points[0].y;
		int left = points[1].x - width;
		SetWindowPos(
			clock->hwnd,
			nullptr,
			left,
			points[0].y,
			width,
			height,
			SWP_NOZORDER | SWP_NOACTIVATE);
		clock->currentWidth = GetClockWidth(clock);
	}

	COLORREF TextColorForBackground(COLORREF background)
	{
		int luminance = (GetRValue(background) * 299 + GetGValue(background) * 587 + GetBValue(background) * 114) / 1000;
		return luminance < 128 ? RGB(255, 255, 255) : RGB(0, 0, 0);
	}

	void UpdateLegacyClock(LegacyClock* clock)
	{
		if (!clock || !clock->active)
			return;

		SharedSnapshot snapshot = {};
		bool usable = ReadSharedSnapshot(snapshot);
		bool hide = usable && MonitorFormat(clock->hwnd, snapshot) == 2;
		if (hide != clock->hidden)
		{
			ShowWindow(clock->hwnd, hide ? SW_HIDE : (clock->originallyVisible ? SW_SHOWNOACTIVATE : SW_HIDE));
			clock->hidden = hide;
		}
		bool custom = usable && !hide && snapshot.visible && UseCustomFormat(clock->hwnd, snapshot);
		if (!custom)
		{
			if (GetClockWidth(clock) != clock->originalWidth)
				ResizeClock(clock, clock->originalWidth);
			InvalidateRect(clock->hwnd, nullptr, TRUE);
			return;
		}

		UINT dpi = GetWindowDpiSafe(clock->hwnd);
		EnsureClockFonts(clock, snapshot, dpi);

		int timeWidth = 0;
		int dateWidth = 0;
		HDC dc = GetDC(clock->hwnd);
		if (dc)
		{
			timeWidth = MeasureLine(dc, clock->timeFont, snapshot.timeLine);
			dateWidth = MeasureLine(dc, clock->dateFont, snapshot.dateLine);
			ReleaseDC(clock->hwnd, dc);
		}

		int padding = ScaleForDpi(8, dpi);
		int desired = (timeWidth > dateWidth ? timeWidth : dateWidth) + padding * 2;
		int maxWidth = clock->originalWidth + ScaleForDpi(120, dpi);
		if (desired > maxWidth)
			desired = maxWidth;
		if (desired < clock->originalWidth)
			desired = clock->originalWidth;

		if (desired != GetClockWidth(clock))
			ResizeClock(clock, desired);

		InvalidateRect(clock->hwnd, nullptr, FALSE);
	}

	void PaintLegacyClock(LegacyClock* clock)
	{
		if (!clock || !clock->active)
			return;

		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot) || !snapshot.visible || !UseCustomFormat(clock->hwnd, snapshot))
			return;

		UINT dpi = GetWindowDpiSafe(clock->hwnd);
		EnsureClockFonts(clock, snapshot, dpi);

		HDC dc = GetDC(clock->hwnd);
		if (!dc)
			return;

		RECT client = {};
		GetClientRect(clock->hwnd, &client);
		if (client.right <= client.left || client.bottom <= client.top)
		{
			ReleaseDC(clock->hwnd, dc);
			return;
		}

		// 原生过程已经画过背景；从左上角空白处取一个像素，保证深浅色、主题色、强调色都与任务栏一致。
		COLORREF background = GetPixel(dc, 2, 2);
		if (background == CLR_INVALID)
			background = GetSysColor(COLOR_3DFACE);

		HBRUSH brush = CreateSolidBrush(background);
		if (brush)
		{
			FillRect(dc, &client, brush);
			DeleteObject(brush);
		}

		COLORREF foreground = snapshot.textColor != 0
			? static_cast<COLORREF>(snapshot.textColor)
			: TextColorForBackground(background);

		SetBkMode(dc, TRANSPARENT);
		SetTextColor(dc, foreground);

		int timeHeight = ScaleForDpi(ClampInt(snapshot.fontSize + 3, 10, 28), dpi);
		int dateHeight = ScaleForDpi(ClampInt(snapshot.fontSize, 8, 24), dpi);
		int gap = ScaleForDpi(2, dpi);
		int total = timeHeight + gap + dateHeight;
		int top = client.top + (client.bottom - client.top - total) / 2;
		if (top < client.top)
			top = client.top;

		int padding = ScaleForDpi(6, dpi);
		UINT align = DT_RIGHT;
		if (snapshot.textAlign == 1)
			align = DT_CENTER;
		else if (snapshot.textAlign == 2)
			align = DT_LEFT;

		RECT timeRect = { client.left + padding, top, client.right - padding, top + timeHeight };
		RECT dateRect = { client.left + padding, top + timeHeight + gap, client.right - padding, top + total };

		if (clock->timeFont)
		{
			HGDIOBJ previous = SelectObject(dc, clock->timeFont);
			DrawTextW(dc, snapshot.timeLine, -1, &timeRect,
				DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX | align);
			if (previous)
				SelectObject(dc, previous);
		}

		if (clock->dateFont)
		{
			HGDIOBJ previous = SelectObject(dc, clock->dateFont);
			DrawTextW(dc, snapshot.dateLine, -1, &dateRect,
				DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX | align);
			if (previous)
				SelectObject(dc, previous);
		}

		ReleaseDC(clock->hwnd, dc);
	}

	LRESULT CALLBACK LegacyClockProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
	{
		LegacyClock* clock = FindLegacyClock(hwnd);
		if (!clock || !clock->oldProc)
			return DefWindowProcW(hwnd, message, wParam, lParam);

		switch (message)
		{
		case WM_PAINT:
		{
			LRESULT result = CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
			PaintLegacyClock(clock);
			return result;
		}
		case WM_ERASEBKGND:
			return 1;
		case WM_TIMER:
			if (wParam == CLOCKTAP_CLOCK_TIMER)
			{
				UpdateLegacyClock(clock);
				return 0;
			}
			break;
		case CLOCKTAP_MSG_INSTALL:
			// 由窗口所属线程安装定时器，WM_TIMER 才能回到这里。
			SetTimer(hwnd, CLOCKTAP_CLOCK_TIMER, 1000, nullptr);
			InterlockedExchange(&clock->timerInstalled, 1);
			UpdateLegacyClock(clock);
			InvalidateRect(hwnd, nullptr, TRUE);
			Log(L"LEGACY-TIMER hwnd=%p", hwnd);
			return 0;
		case CLOCKTAP_MSG_UNINSTALL:
		{
			KillTimer(hwnd, CLOCKTAP_CLOCK_TIMER);
			if (clock->hidden && clock->originallyVisible)
				ShowWindow(hwnd, SW_SHOWNOACTIVATE);
			clock->hidden = false;
			InterlockedExchange(&clock->timerInstalled, 0);
			if (clock->currentWidth != clock->originalWidth)
				ResizeClock(clock, clock->originalWidth);

			WNDPROC oldProc = clock->oldProc;
			InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(oldProc));
			InterlockedExchange(&clock->active, 0);
			clock->hwnd = nullptr;
			clock->oldProc = nullptr;
			DeleteClockFonts(clock);
			if (GetWindowLongPtrW(hwnd, GWLP_WNDPROC) == reinterpret_cast<LONG_PTR>(clock->relay->entry))
				SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(oldProc));
			InvalidateRect(hwnd, nullptr, TRUE);
			Log(L"LEGACY-UNINSTALL hwnd=%p", hwnd);
			return 0;
		}
		case WM_DPICHANGED:
			if (clock->dpi != 0)
			{
				UINT newDpi = GetWindowDpiSafe(hwnd);
				clock->originalWidth = MulDiv(clock->originalWidth, static_cast<int>(newDpi), static_cast<int>(clock->dpi));
				clock->currentWidth = clock->originalWidth;
			}
			DeleteClockFonts(clock);
			UpdateLegacyClock(clock);
			break;
		case WM_THEMECHANGED:
		case WM_SETTINGCHANGE:
			UpdateLegacyClock(clock);
			break;
		case WM_DESTROY:
			KillTimer(hwnd, CLOCKTAP_CLOCK_TIMER);
			if (clock->hidden && clock->originallyVisible)
				ShowWindow(hwnd, SW_SHOWNOACTIVATE);
			clock->hidden = false;
			InterlockedExchange(&clock->timerInstalled, 0);
			// 保留记录，等 WM_NCDESTROY 先把消息转发给原窗口过程后再退役；
			// 否则这里清掉 active 会让 NCDESTROY 找不到 oldProc，跳过一次清理。
			return CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
		case WM_NCDESTROY:
		{
			LRESULT result = CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
			clock->active = 0;
			clock->hwnd = nullptr;
			InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(clock->oldProc));
			clock->oldProc = nullptr;
			InterlockedExchange(&clock->timerInstalled, 0);
			DeleteClockFonts(clock);
			return result;
		}
		default:
			break;
		}

		return CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
	}

	void InstallLegacyClock(HWND hwnd)
	{
		if (!hwnd || !IsWindow(hwnd))
			return;

		WNDPROC oldProc = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(hwnd, GWLP_WNDPROC));
		if (!oldProc)
			return;

		LONG index = -1;
		bool needsTimerInstall = false;
		AcquireSRWLockExclusive(&g_clockLock);
		for (LONG i = 0; i < g_clockCount; ++i)
		{
			if (g_clocks[i].active && g_clocks[i].hwnd == hwnd)
			{
				// 已经子类化过：只补发安装消息，避免定时器曾经丢失后永远不再刷新。
				index = -2;
				needsTimerInstall = g_clocks[i].timerInstalled == 0;
				break;
			}
			if (!g_clocks[i].active && index < 0)
				index = i;
		}

		if (index == -2 || (index >= 0 && g_clocks[index].relay && oldProc == reinterpret_cast<WNDPROC>(g_clocks[index].relay->entry)))
		{
			// 窗口过程已经是自己的子类化过程：再设一次会让 oldProc 指向自己，转发消息时无限递归。
			ReleaseSRWLockExclusive(&g_clockLock);
			if (needsTimerInstall)
				PostMessageW(hwnd, CLOCKTAP_MSG_INSTALL, 0, 0);
			return;
		}

		if (index < 0 && g_clockCount < CLOCKTAP_MAX_CLOCKS)
			index = g_clockCount++;

		if (index >= 0)
		{
			LegacyClock* clock = &g_clocks[index];
			DeleteClockFonts(clock);
			clock->relay = CreateRelay(reinterpret_cast<void*>(LegacyClockProc), 4);
			if (!clock->relay)
			{
				ReleaseSRWLockExclusive(&g_clockLock);
				return;
			}
			clock->hwnd = hwnd;
			clock->oldProc = oldProc;
			clock->originalWidth = 0;
			clock->currentWidth = 0;
			clock->fontSize = 0;
			clock->dpi = 0;
			clock->fontFamily[0] = L'\0';
			clock->timerInstalled = 0;
			clock->hidden = false;
			clock->originallyVisible = IsWindowVisible(hwnd) != FALSE;
			clock->active = 1;
		}
		ReleaseSRWLockExclusive(&g_clockLock);

		if (index < 0)
			return;

		RECT rect = {};
		if (GetWindowRect(hwnd, &rect))
		{
			g_clocks[index].originalWidth = rect.right - rect.left;
			g_clocks[index].currentWidth = g_clocks[index].originalWidth;
		}
		g_clocks[index].dpi = GetWindowDpiSafe(hwnd);

		SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(g_clocks[index].relay->entry));
		// 定时器由窗口所属线程安装：这里只投递消息，等待 LegacyClockProc 处理。
		if (!PostMessageW(hwnd, CLOCKTAP_MSG_INSTALL, 0, 0))
		{
			Log(L"LEGACY-INSTALL post failed hwnd=%p err=%lu", hwnd, GetLastError());
			InvalidateRect(hwnd, nullptr, TRUE);
		}
		Log(L"LEGACY-INSTALL hwnd=%p width=%d", hwnd, g_clocks[index].originalWidth);
	}

	void InstallLegacyClockForTaskbar(HWND taskbar)
	{
		if (!taskbar)
			return;

		HWND notify = FindWindowExW(taskbar, nullptr, L"TrayNotifyWnd", nullptr);
		HWND clock = FindWindowExW(notify ? notify : taskbar, nullptr, L"TrayClockWClass", nullptr);
		if (!clock && notify)
			clock = FindWindowExW(taskbar, nullptr, L"TrayClockWClass", nullptr);
		if (clock)
			InstallLegacyClock(clock);
	}

	BOOL CALLBACK EnumSecondaryTaskbars(HWND hwnd, LPARAM)
	{
		wchar_t className[64] = {};
		if (GetClassNameW(hwnd, className, _countof(className)) > 0
			&& wcscmp(className, L"Shell_SecondaryTrayWnd") == 0)
		{
			InstallLegacyClockForTaskbar(hwnd);
		}
		return TRUE;
	}

	void InstallLegacyClocks()
	{
		ClockOpsGuard guard;
		InstallLegacyClockForTaskbar(FindWindowW(L"Shell_TrayWnd", nullptr));
		EnumWindows(&EnumSecondaryTaskbars, 0);
	}

	void UninstallLegacyClocks()
	{
		ClockOpsGuard guard;

		HWND targets[CLOCKTAP_MAX_CLOCKS] = {};
		int count = 0;

		AcquireSRWLockExclusive(&g_clockLock);
		for (LONG i = 0; i < g_clockCount && count < CLOCKTAP_MAX_CLOCKS; ++i)
		{
			if (g_clocks[i].active && g_clocks[i].hwnd != nullptr)
				targets[count++] = g_clocks[i].hwnd;
		}
		ReleaseSRWLockExclusive(&g_clockLock);

		for (int i = 0; i < count; ++i)
		{
			HWND hwnd = targets[i];
			if (!IsWindow(hwnd))
				continue;

			// 卸载也回到窗口所属线程执行：KillTimer、恢复宽度与还原窗口过程都由该线程完成，
			// 避免工作线程直接改窗口状态，也避免卸载与重装在槽位上互相踩踏。
			DWORD_PTR result = 0;
			if (!SendMessageTimeoutW(hwnd, CLOCKTAP_MSG_UNINSTALL, 0, 0,
				SMTO_ABORTIFHUNG | SMTO_BLOCK, 2000, &result))
			{
				Log(L"LEGACY-UNINSTALL timeout hwnd=%p err=%lu", hwnd, GetLastError());
			}
		}

		Log(L"LEGACY-UNINSTALL count=%d", count);
	}

	bool HostIsRunning()
	{
		AcquireSRWLockShared(&g_mapLock);
		bool enabled = g_shared && g_shared->enabled != 0;
		LONG version = g_shared ? g_shared->version : 0;
		ReleaseSRWLockShared(&g_mapLock);
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = GetTickCount64();
		}

		return enabled && GetTickCount64() - g_lastChange <= 5000;
	}

	void ReleaseCallbacks()
	{
		if (g_timeRelay)
			InterlockedExchangePointer(&g_timeRelay->target, reinterpret_cast<void*>(g_timeFormat));
		if (g_dateRelay)
			InterlockedExchangePointer(&g_dateRelay->target, reinterpret_cast<void*>(g_dateFormat));
		Uninstall();
		bool pending;
		do
		{
			UninstallLegacyClocks();
			pending = false;
			for (LONG i = 0; i < g_clockCount; ++i)
			{
				LegacyClock* clock = &g_clocks[i];
				if (clock->active && !IsWindow(clock->hwnd))
				{
					InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(clock->oldProc));
					clock->active = 0;
				}
				pending = pending || clock->active != 0;
			}
			if (pending)
				Sleep(100);
		} while (pending);

		for (;;)
		{
			LONG active = 0;
			for (CallbackRelay* relay = g_relays; relay; relay = relay->next)
				active += relay->active;
			if (active == 0)
				break;
			Sleep(10);
		}

		for (LONG i = 0; i < g_clockCount; ++i)
			DeleteClockFonts(&g_clocks[i]);
		AcquireSRWLockExclusive(&g_mapLock);
		if (g_shared)
			UnmapViewOfFile(g_shared);
		if (g_section)
			CloseHandle(g_section);
		g_shared = nullptr;
		g_section = nullptr;
		ReleaseSRWLockExclusive(&g_mapLock);
	}

	BOOL CALLBACK RefreshTaskbarClock(HWND hwnd, LPARAM)
	{
		wchar_t className[64] = {};
		GetClassNameW(hwnd, className, _countof(className));
		if (wcscmp(className, L"Shell_TrayWnd") == 0 || wcscmp(className, L"Shell_SecondaryTrayWnd") == 0)
			PostMessageW(hwnd, WM_TIMECHANGE, 0, 0);

		return TRUE;
	}

#include "ClockXaml.h"

	DWORD WINAPI Worker(LPVOID)
	{
		for (int attempt = 0; attempt < 100 && !RefreshMapping(); ++attempt)
			Sleep(100);

		bool windows11 = IsWindows11OrGreater();
		InterlockedExchange(&g_isWindows11, windows11 ? 1 : 0);
		if (windows11)
		{
			HMODULE kernel = GetModuleHandleW(L"kernelbase.dll");
			if (!kernel)
				kernel = GetModuleHandleW(L"kernel32.dll");
			g_timeFormat = reinterpret_cast<PFN_GET_TIME_FORMAT_EX>(GetProcAddress(kernel, "GetTimeFormatEx"));
			g_dateFormat = reinterpret_cast<PFN_GET_DATE_FORMAT_EX>(GetProcAddress(kernel, "GetDateFormatEx"));
			if (g_timeFormat && g_dateFormat)
			{
				g_timeRelay = CreateRelay(reinterpret_cast<void*>(HookGetTimeFormatEx), 6, true);
				g_dateRelay = CreateRelay(reinterpret_cast<void*>(HookGetDateFormatEx), 7, true);
			}
			if (!g_timeRelay || !g_dateRelay)
				InterlockedExchange(&g_stop, 1);
			else
				InterlockedExchange(&g_installed, 1);
		}

		ULONGLONG lastScan = 0;
		ULONGLONG lastXaml = 0;
		for (int startup = 0; startup < 10 && !HostIsRunning(); ++startup)
		{
			RefreshMapping();
			Sleep(100);
		}
		while (!g_stop && HostIsRunning())
		{
			if (GetTickCount64() - lastScan >= 3000)
			{
				if (windows11)
					PatchAllModules();
				else
					InstallLegacyClocks();
				if (lastScan == 0)
					EnumWindows(RefreshTaskbarClock, 0);
				lastScan = GetTickCount64();
			}
			if (windows11 && GetTickCount64() - lastXaml >= 1000)
			{
				ClockXaml::Tick();
				lastXaml = GetTickCount64();
			}
			Sleep(100);
		}

		ClockXaml::Stop();
		ReleaseCallbacks();
		EnumWindows(RefreshTaskbarClock, 0);
		Log(L"UNLOADED");
		FreeLibraryAndExitThread(g_module, 0);
	}
}

extern "C" __declspec(dllexport) void RequestClockTapUninstall()
{
	InterlockedExchange(&g_stop, 1);
}

extern "C" STDAPI DllCanUnloadNow()
{
	return S_FALSE;
}

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
	if (reason == DLL_PROCESS_ATTACH)
	{
		g_module = module;
		DisableThreadLibraryCalls(module);
		HANDLE thread = CreateThread(nullptr, 0, &Worker, nullptr, 0, nullptr);
		if (!thread)
			return FALSE;
		CloseHandle(thread);
	}
	return TRUE;
}
