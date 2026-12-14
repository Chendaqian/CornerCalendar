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
	bool restorePending;
	thread_local bool updating;
	ULONGLONG lastAttempt;
	ClockXamlPolicy policy;
	void* volatile updatedTaskbar;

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

	// 宿主负责异步下载。只读与当前已加载 Taskbar.dll 的 RSDS 标识一致的缓存。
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
		path = folder + L"\\symbols\\" + key + L"\\Taskbar.pdb";

		return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES;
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
		HMODULE taskbar = GetModuleHandleW(L"Taskbar.dll");
		std::wstring path;
		if (!taskbar || !GetSymbolFile(taskbar, path) || g_stop || !HostIsRunning())
			return false;
		if (lastAttempt && GetTickCount64() - lastAttempt < 60000)
			return false;
		lastAttempt = GetTickCount64();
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

	bool WriteText(TextOverride& item, const SharedSnapshot& snapshot)
	{
		TextBlock text = item.text.get();
		if (!text || updating || !text.XamlRoot())
			return false;
		winrt::hstring desired(item.date ? snapshot.dateLine : snapshot.timeLine);
		if (text.Text() == desired)
			return true;
		updating = true;
		try { text.Text(desired); }
		catch (...) { updating = false; throw; }
		updating = false;

		return text.Text() == desired;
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

	enum ClockPart { Time = 1, Date = 2, Both = Time | Date, Hidden = 4 };

	int Visit(const DependencyObject& node, HWND taskbar, const SharedSnapshot& snapshot, bool insideClock = false)
	{
		int parts = 0;
		FrameworkElement element = node.try_as<FrameworkElement>();
		if (element)
		{
			winrt::hstring type = winrt::get_class_name(element);
			if (type == L"SystemTray.DateTimeIconContent")
			{
				if (MonitorFormat(taskbar, snapshot) == 2)
				{
					Hide(element, taskbar);
					return Hidden;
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
					if (WriteText(*item, snapshot))
						parts |= item->date ? Date : Time;
				}
			}
		}
		int count = VisualTreeHelper::GetChildrenCount(node);
		for (int index = 0; index < count; ++index)
			parts |= Visit(VisualTreeHelper::GetChild(node, index), taskbar, snapshot, insideClock);

		return parts;
	}

	bool Update(HWND taskbar)
	{
		SharedSnapshot snapshot = {};
		if (!restoreUi && !ReadSharedSnapshot(snapshot))
			return true; // 发布中，保留当前文字、绑定及可见性。
		LONG mode = restoreUi ? 0 : MonitorFormat(taskbar, snapshot);
		bool custom = mode == 1;
		int parts = 0;
		for (auto it = hiddenClocks.begin(); it != hiddenClocks.end();)
		{
			HiddenClock& item = **it;
			if (item.taskbar == taskbar)
			{
				FrameworkElement element = item.element.get();
				if (mode != 2 || !element || !element.XamlRoot())
				{
					Restore(item);
					it = hiddenClocks.erase(it);
					continue;
				}
				parts |= Hidden;
			}
			++it;
		}
		for (auto it = overrides.begin(); it != overrides.end();)
		{
			TextOverride& item = **it;
			if (item.taskbar == taskbar)
			{
				if (!custom || !WriteText(item, snapshot))
				{
					Restore(item);
					it = overrides.erase(it);
					continue;
				}
				parts |= item.date ? Date : Time;
			}
			++it;
		}
		// 已缓存的时钟仍在树中时，无需逐秒遍历整个任务栏。
		int expected = custom ? Both : Hidden;
		if (mode == 0 || parts == expected)
			return true;
		FrameworkElement root = TaskbarRoot(taskbar);

		return root && Visit(root, taskbar, snapshot) == expected;
	}

	LRESULT CALLBACK UiCallback(int code, WPARAM wParam, LPARAM lParam)
	{
		if (code >= 0)
		{
			const CWPSTRUCT* message = reinterpret_cast<const CWPSTRUCT*>(lParam);
			if (message->message == uiMessage && message->wParam == reinterpret_cast<WPARAM>(g_module))
			{
				try
				{
					if (Update(message->hwnd))
						InterlockedExchangePointer(&updatedTaskbar, message->hwnd);
				}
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
		ClockDispatchResult& dispatch = *reinterpret_cast<ClockDispatchResult*>(context);
		InterlockedExchangePointer(&updatedTaskbar, nullptr);
		HHOOK hook = SetWindowsHookExW(WH_CALLWNDPROC, reinterpret_cast<HOOKPROC>(uiRelay->entry), nullptr, thread);
		DWORD_PTR result = 0;
		bool ok = hook && SendMessageTimeoutW(taskbar, uiMessage, reinterpret_cast<WPARAM>(g_module), 0,
			SMTO_ABORTIFHUNG | SMTO_BLOCK, 1000, &result);
		if (hook)
			UnhookWindowsHookEx(hook);
		dispatch.Record(ok && updatedTaskbar == taskbar);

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
		ClockDispatchResult result;

		return EnumWindows(SendUpdate, reinterpret_cast<LPARAM>(&result))
			&& result.Complete(restore);
	}

	void Tick()
	{
		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot))
			return;

		bool allCustom = AllCustom(snapshot.monitors, snapshot.monitorCount);
		if (policy.CanTry(allCustom, GetTickCount64()) && ResolveSymbols())
		{
			if (InterlockedExchange(&g_perMonitorXaml, 1) == 0)
				EnumWindows(RefreshTaskbarClock, 0);
			bool success = Dispatch(false);
			if (!policy.ShouldFallback(allCustom, success, GetTickCount64()))
				return;
		}

		// 单屏无响应时继续重试恢复，不能因此阻止其他屏幕使用全局回退。
		if (g_perMonitorXaml || restorePending)
			restorePending = !Dispatch(true);
		bool changed = InterlockedExchange(&g_perMonitorXaml, 0) != 0;
		if (allCustom || changed)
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
