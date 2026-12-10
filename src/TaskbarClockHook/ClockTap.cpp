// 任务栏时钟文本接管：在 explorer 进程内挂钩 GetTimeFormatEx / GetDateFormatEx，
// 把任务栏系统托盘时钟自身的格式化结果替换成共享内存中的自定义两行文本。
//
// 关键点（来自对 Windows 11 26300 的实测）：
//   - 可见的时钟文本由 SystemTray.dll 调用 GetTimeFormatEx(fmt=nullptr, flags=0x2/0x6)
//     和 GetDateFormatEx(fmt=nullptr, flags=0x41) 生成，调用者是 SystemTray.dll。
//   - 因此只需替换这两个调用的返回值，系统自带的两个 TextBlock 会原样渲染我们的文本，
//     不需要创建/挂接任何 XAML 元素，也不会出现“每秒闪回系统样式”。
//   - 判定调用方用栈回溯，不依赖 SystemTray.dll 的具体偏移，版本升级后仍然可用。
#include <windows.h>
#include <psapi.h>
#include <intrin.h>
#include <stdio.h>
#include <stdlib.h>
#include "ClockTextShared.h"

#define CLOCKTAP_MAX_PATCHES 512

namespace
{
    typedef int (WINAPI* PFN_GET_TIME_FORMAT_EX)(LCID, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int);
    typedef int (WINAPI* PFN_GET_DATE_FORMAT_EX)(LCID, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int, LPCWSTR);

    struct IatPatch
    {
        ULONG_PTR* slot;
        ULONG_PTR original;
    };

    HMODULE g_module;
    ClockTapShared* g_shared;
    PFN_GET_TIME_FORMAT_EX g_timeFormat;
    PFN_GET_DATE_FORMAT_EX g_dateFormat;
    HMODULE g_systemTray;
    IatPatch g_patches[CLOCKTAP_MAX_PATCHES];
    volatile LONG g_patchCount;
    volatile LONG g_installed;
    LONG g_lastVersion;
    ULONGLONG g_lastChange;
    HANDLE g_section;
    SRWLOCK g_mapLock = SRWLOCK_INIT;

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

    bool CallerIsSystemTray()
    {
        if (!g_systemTray)
        {
            g_systemTray = GetModuleHandleW(L"SystemTray.dll");
        }
        if (!g_systemTray)
            return false;

        void* frames[6] = {};
        USHORT count = RtlCaptureStackBackTrace(1, _countof(frames), frames, nullptr);
        for (USHORT i = 0; i < count; ++i)
        {
            HMODULE module = nullptr;
            if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                   reinterpret_cast<LPCWSTR>(frames[i]), &module) && module == g_systemTray)
            {
                return true;
            }
        }
        return false;
    }

    // 读取共享内存：定长字符串；version 为序列锁，读写期间版本变化就放弃本次接管。
    bool ReadSharedLine(wchar_t* timeLine, size_t timeCapacity, wchar_t* dateLine, size_t dateCapacity)
    {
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
        LONG enabled = shared->enabled;
        wcsncpy_s(timeLine, timeCapacity, shared->timeLine, _TRUNCATE);
        wcsncpy_s(dateLine, dateCapacity, shared->dateLine, _TRUNCATE);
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

        bool usable = enabled != 0 && timeLine[0] != L'\0';
        ReleaseSRWLockShared(&g_mapLock);
        return usable;
    }

    int WriteOut(const wchar_t* text, LPWSTR out, int capacity)
    {
        int length = (int)wcslen(text);
        if (!out || capacity <= 0)
            return length;
        int copy = length < capacity - 1 ? length : capacity - 1;
        memcpy(out, text, (size_t)copy * sizeof(wchar_t));
        out[copy] = L'\0';
        return copy;
    }

    int WINAPI HookGetTimeFormatEx(LCID locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity)
    {
        if (format == nullptr && CallerIsSystemTray())
        {
            wchar_t timeLine[CLOCKTAP_LINE_CAPACITY] = {};
            wchar_t dateLine[CLOCKTAP_LINE_CAPACITY] = {};
            if (ReadSharedLine(timeLine, _countof(timeLine), dateLine, _countof(dateLine)))
            {
                Log(L"GTF-SUB flags=0x%X text=%s", flags, timeLine);
                return WriteOut(timeLine, out, capacity);
            }
        }
        return g_timeFormat(locale, flags, time, format, out, capacity);
    }

    int WINAPI HookGetDateFormatEx(LCID locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity, LPCWSTR calendar)
    {
        // 0x41 = DATE_SHORTDATE | DATE_AUTOLAYOUT，正是任务栏时钟第二行；长日期（0x42，悬停提示等）保持系统行为。
        if (format == nullptr && flags == 0x41 && CallerIsSystemTray())
        {
            wchar_t timeLine[CLOCKTAP_LINE_CAPACITY] = {};
            wchar_t dateLine[CLOCKTAP_LINE_CAPACITY] = {};
            if (ReadSharedLine(timeLine, _countof(timeLine), dateLine, _countof(dateLine)) && dateLine[0] != L'\0')
            {
                Log(L"GDF-SUB flags=0x%X text=%s", flags, dateLine);
                return WriteOut(dateLine, out, capacity);
            }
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
                    hook = reinterpret_cast<ULONG_PTR>(&HookGetTimeFormatEx);
                else if (strcmp(name, "GetDateFormatEx") == 0)
                    hook = reinterpret_cast<ULONG_PTR>(&HookGetDateFormatEx);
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
                    *slot = hook;
                }
                else
                {
                    InterlockedDecrement(&g_patchCount);
                }
                VirtualProtect(slot, sizeof(ULONG_PTR), protect, &protect);
            }
        }
    }

    void PatchAllModules()
    {
        HMODULE modules[512];
        DWORD needed = 0;
        if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
            return;
        DWORD count = needed / sizeof(HMODULE);
        for (DWORD i = 0; i < count; ++i)
        {
            PatchModule(modules[i]);
        }
    }

    void Uninstall()
    {
        if (InterlockedExchange(&g_installed, 0) == 0)
            return;
        LONG count = g_patchCount;
        for (LONG i = 0; i < count; ++i)
        {
            if (g_patches[i].slot && *g_patches[i].slot != g_patches[i].original)
            {
                DWORD protect = 0;
                if (VirtualProtect(g_patches[i].slot, sizeof(ULONG_PTR), PAGE_READWRITE, &protect))
                {
                    *g_patches[i].slot = g_patches[i].original;
                    VirtualProtect(g_patches[i].slot, sizeof(ULONG_PTR), protect, &protect);
                }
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
        g_lastChange = now;
        ReleaseSRWLockExclusive(&g_mapLock);
        return true;
    }

    DWORD WINAPI Worker(LPVOID)
    {
        // 共享内存由宿主创建；宿主可能稍后才创建，重试 10 秒。
        for (int attempt = 0; attempt < 100 && !RefreshMapping(); ++attempt)
            Sleep(100);

        HMODULE kernel = GetModuleHandleW(L"kernelbase.dll");
        if (!kernel)
            kernel = GetModuleHandleW(L"kernel32.dll");
        g_timeFormat = reinterpret_cast<PFN_GET_TIME_FORMAT_EX>(GetProcAddress(kernel, "GetTimeFormatEx"));
        g_dateFormat = reinterpret_cast<PFN_GET_DATE_FORMAT_EX>(GetProcAddress(kernel, "GetDateFormatEx"));
        Log(L"START shared=%p gtf=%p gdf=%p", g_shared, g_timeFormat, g_dateFormat);
        if (!g_timeFormat || !g_dateFormat)
            return 0;

        PatchAllModules();
        InterlockedExchange(&g_installed, 1);
        Log(L"PATCHED %d", g_patchCount);

        // 系统模块可能后加载（例如任务栏 XAML 岛屿重建），定期补打一次，开销可忽略。
        for (;;)
        {
            Sleep(3000);
            RefreshMapping();
            PatchAllModules();
        }
    }
}

extern "C" __declspec(dllexport) void RequestClockTapUninstall()
{
    Uninstall();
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
        HMODULE pinned = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                           reinterpret_cast<LPCWSTR>(module), &pinned);
        HANDLE thread = CreateThread(nullptr, 0, &Worker, nullptr, 0, nullptr);
        if (thread)
        {
            CloseHandle(thread);
        }
    }
    return TRUE;
}






