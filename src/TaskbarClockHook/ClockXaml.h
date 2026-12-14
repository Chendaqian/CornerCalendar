// Windows 11 按显示器修改原生 TextBlock；所有 XAML 访问均回到任务栏所属线程。
#pragma once

namespace ClockXaml
{
	using namespace winrt::Windows::UI::Xaml;
	using namespace winrt::Windows::UI::Xaml::Controls;
	using winrt::Windows::UI::Xaml::Media::VisualTreeHelper;
	using winrt::Windows::UI::Xaml::Data::Binding;

	struct HostSymbols
	{
		void* primary = nullptr;
		void* secondary = nullptr;
		void* height = nullptr;
		int rootOffset = 0;
		std::vector<ULONG_PTR> primaryTables;
		std::vector<ULONG_PTR> secondaryTables;
	};

	struct TextOverride
	{
		winrt::weak_ref<TextBlock> text;
		Binding binding{ nullptr };
		winrt::hstring original;
		bool date = false;
		int64_t token = 0;
		HWND taskbar = nullptr;
	};

	struct HiddenClock
	{
		winrt::weak_ref<FrameworkElement> element;
		Binding binding{ nullptr };
		Visibility original;
		int64_t token = 0;
		HWND taskbar = nullptr;
	};

	std::vector<std::unique_ptr<HiddenClock>> hiddenClocks;
	HostSymbols symbols;
	std::vector<std::unique_ptr<TextOverride>> overrides;
	CallbackRelay* uiRelay;
	UINT uiMessage;
	bool restoreUi;
	thread_local bool updating;
	ULONGLONG lastAttempt;
	// 每次调度成功写入的 TextBlock 数：Tick 用它判断直写是否真的生效，失效时回退钩子。
	volatile LONG applied;
	// 连续找不到时钟元素的次数，以及暂停重试的时间点。
	LONG misses;
	ULONGLONG retryAt;

	bool ReadPointer(void* address, void** result)
	{
		__try
		{
			*result = *static_cast<void**>(address);
			return true;
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			return false;
		}
	}

	struct InternetHandle
	{
		HINTERNET value;
		explicit InternetHandle(HINTERNET handle) : value(handle) {}
		~InternetHandle() { if (value) InternetCloseHandle(value); }
		InternetHandle(const InternetHandle&) = delete;
	};

	// 仅下载与当前 Taskbar.dll 的 RSDS 标识一致的微软公开符号，按系统版本缓存。
	bool GetSymbolFile(HMODULE module, std::wstring& path)
	{
		BYTE* base = reinterpret_cast<BYTE*>(module);
		IMAGE_NT_HEADERS* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
		IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_DEBUG];
		IMAGE_DEBUG_DIRECTORY* entries = reinterpret_cast<IMAGE_DEBUG_DIRECTORY*>(base + directory.VirtualAddress);
		struct CodeView { DWORD signature; GUID guid; DWORD age; char file[1]; };
		CodeView* cv = nullptr;
		for (DWORD i = 0; i < directory.Size / sizeof(IMAGE_DEBUG_DIRECTORY); ++i)
		{
			if (entries[i].Type == IMAGE_DEBUG_TYPE_CODEVIEW && entries[i].SizeOfData >= 25)
			{
				CodeView* candidate = reinterpret_cast<CodeView*>(base + entries[i].AddressOfRawData);
				if (candidate->signature == 0x53445352)
					cv = candidate;
			}
		}
		if (!cv)
			return false;
		WCHAR key[64] = {};
		const GUID& id = cv->guid;
		swprintf_s(key, L"%08lX%04X%04X%02X%02X%02X%02X%02X%02X%02X%02X%lX",
			id.Data1, id.Data2, id.Data3, id.Data4[0], id.Data4[1], id.Data4[2], id.Data4[3],
			id.Data4[4], id.Data4[5], id.Data4[6], id.Data4[7], cv->age);
		WCHAR local[MAX_PATH] = {};
		if (!GetEnvironmentVariableW(L"LOCALAPPDATA", local, _countof(local)))
			return false;
		std::wstring folder = std::wstring(local) + L"\\CornerCalendar";
		CreateDirectoryW(folder.c_str(), nullptr);
		folder += L"\\symbols";
		CreateDirectoryW(folder.c_str(), nullptr);
		folder += L"\\" + std::wstring(key);
		CreateDirectoryW(folder.c_str(), nullptr);
		path = folder + L"\\Taskbar.pdb";
		if (GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES)
			return true;

		// 用 WinINet 下载：它会跟随系统（IE）代理设置。WinHTTP 默认直连，
		// 在需要本地代理才能访问外网的机器上会卡住并留下 0 字节临时文件。
		InternetHandle session(InternetOpenW(L"CornerCalendar/1.4", INTERNET_OPEN_TYPE_PRECONFIG,
			nullptr, nullptr, 0));
		if (!session.value)
			return false;
		DWORD timeout = 10000;
		InternetSetOptionW(session.value, INTERNET_OPTION_CONNECT_TIMEOUT, &timeout, sizeof(timeout));
		InternetSetOptionW(session.value, INTERNET_OPTION_RECEIVE_TIMEOUT, &timeout, sizeof(timeout));
		InternetHandle connection(InternetConnectW(session.value, L"msdl.microsoft.com", INTERNET_DEFAULT_HTTPS_PORT,
			nullptr, nullptr, INTERNET_SERVICE_HTTP, 0, 0));
		std::wstring resource = L"/download/symbols/Taskbar.pdb/" + std::wstring(key) + L"/Taskbar.pdb";
		const wchar_t* accept[] = { L"*/*", nullptr };
		InternetHandle request(connection.value ? HttpOpenRequestW(connection.value, L"GET", resource.c_str(),
			nullptr, nullptr, accept, INTERNET_FLAG_SECURE | INTERNET_FLAG_RELOAD | INTERNET_FLAG_NO_CACHE_WRITE, 0) : nullptr);
		if (!request.value || !HttpSendRequestW(request.value, nullptr, 0, nullptr, 0))
			return false;
		DWORD status = 0, statusSize = sizeof(status);
		if (!HttpQueryInfoW(request.value, HTTP_QUERY_STATUS_CODE | HTTP_QUERY_FLAG_NUMBER,
			&status, &statusSize, nullptr) || status != 200)
			return false;
		std::wstring temporary = path + L".tmp";
		HANDLE file = CreateFileW(temporary.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
		if (file == INVALID_HANDLE_VALUE)
			return false;
		bool complete = false;
		BYTE buffer[32768];
		ULONGLONG started = GetTickCount64();
		while (!g_stop && HostIsRunning() && GetTickCount64() - started < 60000)
		{
			DWORD length = 0, written = 0;
			if (!InternetReadFile(request.value, buffer, sizeof(buffer), &length))
				break;
			if (!length)
			{
				complete = true;
				break;
			}
			if (!WriteFile(file, buffer, length, &written, nullptr) || written != length)
				break;
		}
		CloseHandle(file);
		if (complete)
			complete = MoveFileExW(temporary.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING) != FALSE;
		if (!complete)
			DeleteFileW(temporary.c_str());

		return complete;
	}

	BOOL CALLBACK CollectSymbol(PSYMBOL_INFO symbol, ULONG, void* context)
	{
		HostSymbols* found = static_cast<HostSymbols*>(context);
		std::string name(symbol->Name, symbol->NameLen);
		if (name.find("CSecondaryTaskBand::") == 0 && name.find("vftable") != std::string::npos)
			found->secondaryTables.push_back(static_cast<ULONG_PTR>(symbol->Address));
		else if (name.find("CTaskBand::") == 0 && name.find("vftable") != std::string::npos)
			found->primaryTables.push_back(static_cast<ULONG_PTR>(symbol->Address));
		else if (name == "CSecondaryTaskBand::GetTaskbarHost")
			found->secondary = reinterpret_cast<void*>(symbol->Address);
		else if (name == "CTaskBand::GetTaskbarHost")
			found->primary = reinterpret_cast<void*>(symbol->Address);
		else if (name.find("TaskbarHost::FrameHeight") != std::string::npos && !found->height)
			found->height = reinterpret_cast<void*>(symbol->Address);

		return TRUE;
	}

	bool ResolveSymbols()
	{
		if (symbols.primary && symbols.secondary && symbols.rootOffset)
			return true;
		if (lastAttempt && GetTickCount64() - lastAttempt < 60000)
			return false;
		lastAttempt = GetTickCount64();
		HMODULE taskbar = GetModuleHandleW(L"Taskbar.dll");
		std::wstring path;
		if (!taskbar || !GetSymbolFile(taskbar, path) || g_stop || !HostIsRunning())
			return false;
		HANDLE process = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, FALSE, GetCurrentProcessId());
		if (!process)
			return false;
		HostSymbols found;
		if (SymInitializeW(process, nullptr, FALSE))
		{
			SymSetOptions(SymGetOptions() | SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
			BYTE* base = reinterpret_cast<BYTE*>(taskbar);
			IMAGE_NT_HEADERS* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
			DWORD64 loaded = SymLoadModuleExW(process, nullptr, path.c_str(), L"CornerCalendarTaskbar",
				reinterpret_cast<DWORD64>(taskbar), nt->OptionalHeader.SizeOfImage, nullptr, 0);
			if (loaded)
			{
				SymEnumSymbols(process, loaded, "*TaskBand*", CollectSymbol, &found);
				SymEnumSymbols(process, loaded, "*FrameHeight*", CollectSymbol, &found);
			}
			SymCleanup(process);
		}
		CloseHandle(process);
		if (found.height)
		{
			const BYTE* code = static_cast<const BYTE*>(found.height);
			if (code[0] == 0x48 && code[1] == 0x83 && code[2] == 0xEC
				&& code[4] == 0x48 && code[5] == 0x83 && code[6] == 0xC1)
				found.rootOffset = code[7];
		}
		if (!found.primary || !found.secondary || !found.rootOffset
			|| found.primaryTables.empty() || found.secondaryTables.empty())
		{
			Log(L"XAML-SYMBOLS unavailable err=%lu", GetLastError());
			return false;
		}
		symbols = found;
		Log(L"XAML-SYMBOLS ready offset=%d", symbols.rootOffset);

		return true;
	}

	void* FindHostSite(BYTE* object, void* method, const std::vector<ULONG_PTR>& tables)
	{
		for (int slot = 0; slot < 24; ++slot)
		{
			void* table = nullptr;
			if (!ReadPointer(object + slot * sizeof(void*), &table))
				continue;
			ULONG_PTR start = reinterpret_cast<ULONG_PTR>(table);
			bool known = false;
			ULONG_PTR end = start + 64 * sizeof(void*);
			for (ULONG_PTR candidate : tables)
			{
				known = known || candidate == start;
				if (candidate > start && candidate < end)
					end = candidate;
			}
			if (!known)
				continue;
			// 同一类的虚表在 .rdata 中可能无间隔地相邻排列，必须在下一张虚表处停止。
			// 跨表找到方法后传错 this 会触发 Explorer 的 CFG 检查。
			for (ULONG_PTR entry = start; entry < end; entry += sizeof(void*))
			{
				void* address = nullptr;
				if (!ReadPointer(reinterpret_cast<void*>(entry), &address))
					break;
				if (address == method)
					return object + slot * sizeof(void*);
			}
		}

		return nullptr;
	}

	FrameworkElement TaskbarRoot(HWND taskbar)
	{
		HWND band = reinterpret_cast<HWND>(GetPropW(taskbar, L"TaskbandHWND"));
		bool primary = band != nullptr;
		if (!band)
			band = FindWindowExW(taskbar, nullptr, L"WorkerW", nullptr);
		BYTE* object = reinterpret_cast<BYTE*>(GetWindowLongPtrW(band, 0));
		void* method = primary ? symbols.primary : symbols.secondary;
		if (!object || !method)
			return nullptr;
		void* site = FindHostSite(object, method, primary ? symbols.primaryTables : symbols.secondaryTables);
		if (!site)
			return nullptr;
		std::shared_ptr<void> host;
		reinterpret_cast<void (WINAPI*)(void*, std::shared_ptr<void>*)>(method)(site, &host);
		void* root = nullptr;
		if (!host || !ReadPointer(static_cast<BYTE*>(host.get()) + symbols.rootOffset, &root) || !root)
			return nullptr;
		FrameworkElement element{ nullptr };
		winrt::com_ptr<IUnknown> unknown;
		unknown.copy_from(reinterpret_cast<IUnknown*>(root));
		element = unknown.try_as<FrameworkElement>();

		return element && element.XamlRoot() ? element.XamlRoot().Content().try_as<FrameworkElement>() : nullptr;
	}

	void WriteText(TextOverride& item, const SharedSnapshot& snapshot)
	{
		TextBlock text = item.text.get();
		if (!text || updating)
			return;
		InterlockedIncrement(&applied);
		winrt::hstring desired(item.date ? snapshot.dateLine : snapshot.timeLine);
		if (text.Text() == desired)
			return;
		updating = true;
		try { text.Text(desired); }
		catch (...) { updating = false; throw; }
		updating = false;
	}

	void Restore(TextOverride& item)
	{
		TextBlock text = item.text.get();
		if (!text)
			return;
		text.UnregisterPropertyChangedCallback(TextBlock::TextProperty(), item.token);
		if (item.binding)
			text.SetBinding(TextBlock::TextProperty(), item.binding);
		else
			text.Text(item.original);
	}

	void Restore(HiddenClock& item)
	{
		FrameworkElement element = item.element.get();
		if (!element)
			return;
		element.UnregisterPropertyChangedCallback(UIElement::VisibilityProperty(), item.token);
		if (item.binding)
			element.SetBinding(UIElement::VisibilityProperty(), item.binding);
		else
			element.Visibility(item.original);
	}

	void Hide(const FrameworkElement& element, HWND taskbar)
	{
		for (const std::unique_ptr<HiddenClock>& existing : hiddenClocks)
			if (existing->element.get() == element)
				return;
		std::unique_ptr<HiddenClock> created = std::make_unique<HiddenClock>();
		created->element = winrt::make_weak(element);
		created->taskbar = taskbar;
		created->original = element.Visibility();
		winrt::Windows::UI::Xaml::Data::BindingExpression binding = element.GetBindingExpression(UIElement::VisibilityProperty());
		if (binding)
			created->binding = binding.ParentBinding();
		created->token = element.RegisterPropertyChangedCallback(UIElement::VisibilityProperty(),
			[](const DependencyObject& sender, const DependencyProperty&)
			{
				UIElement target = sender.as<UIElement>();
				if (target.Visibility() != Visibility::Collapsed)
					target.Visibility(Visibility::Collapsed);
			});
		hiddenClocks.push_back(std::move(created));
		element.Visibility(Visibility::Collapsed);
	}

	void Visit(const DependencyObject& node, HWND taskbar, const SharedSnapshot& snapshot, bool insideClock = false)
	{
		FrameworkElement element = node.try_as<FrameworkElement>();
		if (element)
		{
			winrt::hstring type = winrt::get_class_name(element);
			if (type == L"SystemTray.DateTimeIconContent")
			{
				if (MonitorFormat(taskbar, snapshot) == 2)
				{
					Hide(element, taskbar);
					return;
				}
				insideClock = true;
			}
			if (insideClock)
			{
				TextBlock text = element.try_as<TextBlock>();
				if (text && (element.Name() == L"TimeInnerTextBlock" || element.Name() == L"DateInnerTextBlock"))
				{
					TextOverride* item = nullptr;
					for (const std::unique_ptr<TextOverride>& existing : overrides)
						if (existing->text.get() == text)
							item = existing.get();
					if (!item)
					{
						std::unique_ptr<TextOverride> created = std::make_unique<TextOverride>();
						created->text = winrt::make_weak(text);
						created->taskbar = taskbar;
						created->date = element.Name() == L"DateInnerTextBlock";
						created->original = text.Text();
						winrt::Windows::UI::Xaml::Data::BindingExpression binding = text.GetBindingExpression(TextBlock::TextProperty());
						if (binding)
							created->binding = binding.ParentBinding();
						item = created.get();
						item->token = text.RegisterPropertyChangedCallback(TextBlock::TextProperty(),
							[item](const DependencyObject& sender, const DependencyProperty&)
							{
								if (updating)
									return;
								try
								{
									item->original = sender.as<TextBlock>().Text();
									SharedSnapshot current = {};
									if (ReadSharedSnapshot(current) && UseCustomFormat(item->taskbar, current))
										WriteText(*item, current);
								}
								catch (...) {}
							});
						overrides.push_back(std::move(created));
						Log(L"XAML-CLOCK hwnd=%p name=%s", taskbar, element.Name().c_str());
					}
					WriteText(*item, snapshot);
				}
			}
		}
		int count = VisualTreeHelper::GetChildrenCount(node);
		for (int index = 0; index < count; ++index)
			Visit(VisualTreeHelper::GetChild(node, index), taskbar, snapshot, insideClock);
	}

	void Update(HWND taskbar)
	{
		SharedSnapshot snapshot = {};
		LONG mode = !restoreUi && ReadSharedSnapshot(snapshot) ? MonitorFormat(taskbar, snapshot) : 0;
		bool custom = mode == 1;
		for (auto it = hiddenClocks.begin(); it != hiddenClocks.end();)
		{
			if ((*it)->taskbar == taskbar && (mode != 2 || !(*it)->element.get()))
			{
				Restore(**it);
				it = hiddenClocks.erase(it);
			}
			else
				++it;
		}
		for (auto it = overrides.begin(); it != overrides.end();)
		{
			if ((*it)->taskbar == taskbar && (!custom || !(*it)->text.get()))
			{
				Restore(**it);
				it = overrides.erase(it);
			}
			else
				++it;
		}
		if (mode == 0)
			return;
		FrameworkElement root = TaskbarRoot(taskbar);
		if (root)
			Visit(root, taskbar, snapshot);
	}

	LRESULT CALLBACK UiCallback(int code, WPARAM wParam, LPARAM lParam)
	{
		if (code >= 0)
		{
			const CWPSTRUCT* message = reinterpret_cast<const CWPSTRUCT*>(lParam);
			if (message->message == uiMessage && message->wParam == reinterpret_cast<WPARAM>(g_module))
			{
				try { Update(message->hwnd); }
				catch (const winrt::hresult_error& error) { Log(L"XAML-ERR %08X %s", error.code().value, error.message().c_str()); }
				catch (...) { Log(L"XAML-ERR unknown"); }
			}
		}

		return CallNextHookEx(nullptr, code, wParam, lParam);
	}

	BOOL CALLBACK SendUpdate(HWND taskbar, LPARAM context)
	{
		WCHAR name[64] = {};
		GetClassNameW(taskbar, name, _countof(name));
		if (wcscmp(name, L"Shell_TrayWnd") != 0 && wcscmp(name, L"Shell_SecondaryTrayWnd") != 0)
			return TRUE;
		DWORD process = 0;
		DWORD thread = GetWindowThreadProcessId(taskbar, &process);
		if (process != GetCurrentProcessId())
			return TRUE;
		HHOOK hook = SetWindowsHookExW(WH_CALLWNDPROC, reinterpret_cast<HOOKPROC>(uiRelay->entry), nullptr, thread);
		DWORD_PTR result = 0;
		bool ok = hook && SendMessageTimeoutW(taskbar, uiMessage, reinterpret_cast<WPARAM>(g_module), 0,
			SMTO_ABORTIFHUNG | SMTO_BLOCK, 1000, &result);
		if (hook)
			UnhookWindowsHookEx(hook);
		if (!ok)
			*reinterpret_cast<bool*>(context) = false;

		return TRUE;
	}

	bool Dispatch(bool restore)
	{
		if (!uiRelay)
		{
			if (restore)
				return true;
			uiMessage = RegisterWindowMessageW(L"CornerCalendar.ClockTap.UpdateMonitorFormat");
			uiRelay = CreateRelay(reinterpret_cast<void*>(UiCallback), 3);
			if (!uiRelay)
				return false;
		}
		restoreUi = restore;
		bool success = true;
		EnumWindows(SendUpdate, reinterpret_cast<LPARAM>(&success));

		return success;
	}

	// 连续三次写不到时钟元素，说明符号解析出的接口与当前系统不符，回退钩子并暂停一分钟再试。
	const LONG XAML_MAX_MISSES = 3;
	const ULONGLONG XAML_RETRY_DELAY = 60000;

	void RestoreXaml()
	{
		if (InterlockedExchange(&g_perMonitorXaml, 0) == 0)
			return;
		Dispatch(true);
		EnumWindows(RefreshTaskbarClock, 0);
	}

	void Tick()
	{
		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot))
		{
			RestoreXaml();
			return;
		}

		// 任务栏只在整分左右格式化一次，钩子无法做到秒级刷新与即时生效；符号可用时直接改原生 TextBlock。
		bool ready = GetTickCount64() >= retryAt && ResolveSymbols();
		if (!ready)
		{
			RestoreXaml();
			EnumWindows(RefreshTaskbarClock, 0); // 自定义秒数按秒更新，系统显示秒开关始终由 Windows 控制。
			return;
		}

		InterlockedExchange(&applied, 0);
		if (InterlockedExchange(&g_perMonitorXaml, 1) == 0)
			EnumWindows(RefreshTaskbarClock, 0);
		Dispatch(false);
		if (applied != 0)
		{
			misses = 0;
			return;
		}
		if (++misses < XAML_MAX_MISSES)
			return;
		misses = 0;
		retryAt = GetTickCount64() + XAML_RETRY_DELAY;
		RestoreXaml();
		EnumWindows(RefreshTaskbarClock, 0);
	}

	void Stop()
	{
		if (!uiRelay)
			return;
		while (!Dispatch(true))
			Sleep(100);
		InterlockedExchangePointer(&uiRelay->target, uiRelay->entry + 256);
		while (uiRelay->active)
			Sleep(10);
		overrides.clear();
		hiddenClocks.clear();
		InterlockedExchange(&g_perMonitorXaml, 0);
	}
}
