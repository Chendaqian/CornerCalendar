# CornerCalendar

[![.NET 8](https://img.shields.io/badge/.NET-8-blue)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-purple)](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/)
[![Windows](https://img.shields.io/badge/Platform-Windows-0078d4)](https://www.microsoft.com/windows)
[![GitHub Release](https://img.shields.io/github/v/release/Chendaqian/CornerCalendar?label=Release)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![Build Status](https://img.shields.io/github/actions/workflow/status/Chendaqian/CornerCalendar/release.yml?label=Build)](https://github.com/Chendaqian/CornerCalendar/actions/workflows/release.yml)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)
[![GitHub Stars](https://img.shields.io/github/stars/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/stargazers)
[![GitHub Downloads](https://img.shields.io/github/downloads/Chendaqian/CornerCalendar/total?style=flat)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![GitHub Last Commit](https://img.shields.io/github/last-commit/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/commits/master)

**English | [简体中文](README_zh.md) | [User guide](wiki/wiki.md)**

<div align="center">
  
  ![icon](https://raw.githubusercontent.com/Chendaqian/CornerCalendar/refs/heads/master/src/CornerCalendar/Resources/icon.png)
  
</div>

CornerCalendar is a Windows calendar utility that replaces the taskbar calendar flyout with a compact monthly calendar. It stays in the system tray as an animated runner icon that speeds up with CPU load, opens with a click on the tray runner, and keeps calendar information close without opening a full desktop calendar application.

## Features

- Monthly calendar with lunar dates, traditional festivals, solar terms, legal holidays, and Chinese mainland workday adjustments.
- Four built-in ICS calendars from [YangH9/ChinaCalendar](https://github.com/YangH9/ChinaCalendar): legal holidays and makeup workdays, festivals and observances, solar terms, and lunar dates; all use local caching.
- Daily auspicious and inauspicious activities are calculated with the MIT-licensed [6tail/lunar-csharp](https://github.com/6tail/lunar-csharp) library; ICS-provided values take priority when available.
- ICS subscriptions parsed by [Ical.Net](https://github.com/ical-org/ical.net), including multiple subscriptions, aliases, refresh intervals, and event-color dots.
- RSS 2.0, RSS 1.0 (RDF), and Atom feeds. Click the news button to open or close the independent floating window. It stays open when you hide the calendar. Each article shows up to six lines of its summary when available. Hover anywhere on a news row to highlight it and preview the full headline, source, publication time, and plain-text summary. Open an article in your browser to mark it as read. Read headlines appear in gray. The combined view shows the latest 150 articles by publication time. Click a source to see its latest 60 articles.
- Add up to 20 HTTP(S) feeds with optional aliases in Settings → News. Refresh manually or every 5, 10, 15, 30, 60, 120, or 240 minutes (default 30). Each download has a 15-second timeout. Failed feeds keep their last cached articles. Automatic refresh stops when there are no subscriptions.
- Click a date to open a separate detail window showing lunar information, holidays, and that day's schedules.
- Weather is on by default. Turn it off in Settings → Weather and save to hide the weather card and analog clock and stop weather preloading and scheduled refreshes. Choose IP-based location or enter cities manually. Hover over the weather card to refresh it or use the side arrows to switch between configured cities. Weather is prefetched in the background, cached locally, and refreshed at a configurable 30/60/120/240-minute interval (120 minutes by default).
- Animated tray runner inspired by [RunCat365](https://github.com/runcat-dev/RunCat365) with 40 bundled runners from [RunnerGallery](https://runcat-dev.github.io/RunnerGallery/): animation speed follows CPU load, dark themes are recolored automatically, and a settings tab previews and selects runners.
- Automatic GitHub Release checks with Windows notification center reminders; click a notification to open its release page, or skip that version from the tray menu. The About page includes an automatic-check switch (on by default, checks once 30 seconds after startup) and manual checks.
- Tray context menu, startup option, light/dark/follow-system themes, configurable font size, and settings/about/update pages.
- Custom taskbar time is enabled on all displays by default. In Settings → General, choose custom time, Windows time, or hidden time for each display. Templates support spaces, line breaks, weekdays, and lunar dates. Windows controls its own clock format and seconds; exiting restores native clocks.
- No taskbar overlay windows or system file changes. On Windows 11, the app downloads Microsoft public symbols in the background for second-by-second updates and per-display settings. The cache works offline until a Windows update requires new symbols. Without symbols, uniform custom clocks follow the system refresh schedule and mixed configurations show system clocks.

## Requirements

- Windows 10 version 1809 or later, or Windows 11.
- .NET 8 SDK for development.
- The self-contained release does not require a separate .NET runtime.
- Network access is required for fresh ChinaCalendar, user ICS, RSS/Atom news, geocoding, and weather data. Cached ICS, news, and weather data can be used while offline.

## Download

Download the latest release from [GitHub Releases](https://github.com/Chendaqian/CornerCalendar/releases/latest).

Two Windows x64 packages are published:

- `self-contained`: includes the .NET runtime and is the recommended package for most users.
- `framework`: smaller package that requires the .NET 8 Desktop Runtime.

## Build From Source

```powershell
dotnet build src\CornerCalendar.sln
dotnet test src\CornerCalendar.sln
```

On pull requests, [the test workflow](.github/workflows/test.yml) builds the native clock and runs the managed test suite on Windows. Release tags run the same checks before packaging. A failed check stops the release.

Run the debug build with:

```powershell
.\src\CornerCalendar\bin\Debug\net8.0-windows10.0.17763.0\win-x64\CornerCalendar.exe
```

Create both release variants with:

```powershell
pwsh scripts\Publish-Artifacts.ps1
```

The artifacts are written to `release/` and are not committed to the repository.

## Versioning And Releases

`<Version>` in [`CornerCalendar.csproj`](src/CornerCalendar/CornerCalendar.csproj) controls the generated assembly version. The release workflow builds `CornerCalendar.dll`, reads its actual `AssemblyName.Version`, and uses that value for the artifacts and GitHub Release. The tag only triggers the workflow and must match the detected assembly version, with or without a leading `v`.

Release procedure:

1. Update `<Version>` in `src/CornerCalendar/CornerCalendar.csproj`.
2. Add the matching version to `CHANGELOG.md` using a heading such as `## 1.4.0 - 2026-12-12` and a nonempty change list.
3. Run `pwsh scripts/Publish-Release.ps1` to build the current assembly, commit and push the current branch, create the matching `v<Version>` tag, and push it to GitHub.

If the tag already exists, the script deletes the local and remote tag after pushing the branch, then recreates it at the current commit and pushes it to trigger publishing again. `-WhatIf` previews without deleting tags; `-WaitForRelease` waits for the newly triggered run.

The workflow in [`.github/workflows/release.yml`](.github/workflows/release.yml) validates the tag, builds both packages, uploads them, and creates a GitHub Release named `v<Version>` with the complete matching section from CHANGELOG.md. Both the local script and CI stop if the file or version section is missing, the version is duplicated, the date is invalid, or the body is empty. Use `-WhatIf` to preview the version, release notes, pending changes, and tag without committing or pushing. Add `-WaitForRelease` to wait for and verify the Release after the tag is pushed (run `gh auth login` first).

## Data And Privacy

CornerCalendar stores settings, calendar caches, RSS news cache, weather cache, and error logs under `%LOCALAPPDATA%\CornerCalendar\`:

- `settings.json`: application settings.
- `cache/`: ICS subscription cache files.
- `rss-cache.json`: cached RSS/Atom articles and read links. The app removes a read link when it no longer appears in any cached feed.
- `weather-cache.json`: locally cached weather results.
- `error.log`: application error log.

Weather automatic location uses a public IP geolocation service. Manually configured cities use Open-Meteo geocoding or the QWeather GeoAPI, depending on the selected provider. Calendar URLs and RSS/Atom subscription URLs configured by the user are requested directly by the application.

## Configuration

Settings → General provides a main window animation switch and separate opening and closing durations from 0 to 2000 milliseconds. Opening and closing both default to 600 ms. A value of 0 completes the transition immediately. Animations also follow the Windows animation effects setting.

The Settings window can configure theme, font size, startup behavior, user ICS subscriptions, ICS refresh frequency, RSS news subscriptions and refresh frequency, weather provider, weather locations, weather API URL, weather refresh frequency, display options, and the tray runner. RSS subscriptions, aliases, refresh frequency, and article hover previews are under Settings → News and apply immediately after saving. Removing all subscriptions and saving clears the news cache and read links. The weather provider can be Open-Meteo or QWeather; QWeather uses Ed25519 JWT authentication and requires an API host, developer ID, project ID, key ID, and PEM private key. The weather refresh frequency defaults to 120 minutes and can be changed to 30, 60, or 240 minutes.

## Project Layout

```text
src/
├── CornerCalendar.sln
├── CornerCalendar.Tests/
└── CornerCalendar/
    ├── App.xaml(.cs)                 # composition root, tray runner animation, lifecycle
    ├── Core/Models/                   # calendar, ChinaCalendar, RSS, weather, and runner models
    ├── Core/Services/                 # settings, ICS, ChinaCalendar, RSS news, and weather services
    ├── Core/Helpers/                  # Win32, theme, lunar, startup, runner animation, and icon helpers
    ├── ViewModels/                    # calendar and event presentation logic
    └── Views/                         # popup, settings, detail, and controls
```

## Calendar Data Source

The application uses ICS subscriptions as its only calendar data source. The built-in ChinaCalendar subscriptions are:

- `中国日历-法定节假日`: legal holidays and makeup workdays — [`cal_holiday.ics`](https://yangh9.github.io/ChinaCalendar/cal_holiday.ics).
- `中国日历-节日纪念日`: festivals and observances — [`cal_festival.ics`](https://yangh9.github.io/ChinaCalendar/cal_festival.ics).
- `中国日历-二十四节气`: the 24 solar terms — [`cal_solarTerm.ics`](https://yangh9.github.io/ChinaCalendar/cal_solarTerm.ics).
- `中国日历-农历`: lunar dates and almanac information — [`cal_lunar.ics`](https://yangh9.github.io/ChinaCalendar/cal_lunar.ics).

User-added calendars are also loaded through ICS. The Windows system calendar is not used by the application.

RSS/Atom news is a separate reading feature shown only in its own window. It is not written to the calendar, date details, or schedule events, and is not a regular calendar subscription.

## License

CornerCalendar is released under the [MIT License](LICENSE.txt).

## Weather Icons

The QWeather icons are provided by [QWeather Icons](https://icons.qweather.com/) and are used under the [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) license; all rights remain with QWeather. The icon font and its license are distributed with the application, with the license text at `Resources/Fonts/qweather-icons-LICENSE.txt`.

## Contributors

<a href="https://github.com/Chendaqian/CornerCalendar/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=Chendaqian/CornerCalendar" />
</a>

## Star History

<a href="https://www.star-history.com/?repos=Chendaqian%2FCornerCalendar&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&theme=dark&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
 </picture>
</a>
