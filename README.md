# EasyLocalDrop

**Локальная передача файлов, папок и текста между Windows‑ПК и Android‑телефоном по Wi‑Fi.**
Без облака, аккаунтов, интернета и установки серверов — только два устройства в одной сети.

[![CI](https://github.com/lokcal-dev/EasyLocalDrop/actions/workflows/ci.yml/badge.svg)](https://github.com/lokcal-dev/EasyLocalDrop/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lokcal-dev/EasyLocalDrop?label=release&color=f2a44a)](https://github.com/lokcal-dev/EasyLocalDrop/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Поддержать автора](https://img.shields.io/badge/%D0%BF%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C-CloudTips-f2a44a)](https://pay.cloudtips.ru/p/0c17d4c1)

<p align="center">
  <img src="docs/screenshots/windows-connect.png" width="290" alt="EasyLocalDrop на ПК: подключение телефона по QR">
  <img src="docs/screenshots/windows-transfer.png" width="290" alt="Передача файла с ПК на телефон">
  <img src="docs/screenshots/android-home.png" width="240" alt="EasyLocalDrop на Android">
</p>

## Почему EasyLocalDrop

- **Быстро и локально.** Файлы идут напрямую по LAN (HTTP внутри сети), а не через сторонний сервер.
- **ПК ↔ телефон.** Передача в обе стороны, текст, файлы любых размеров, папки (ZIP), история и отмена.
- **Без приложений‑посредников.** На Android — нативное приложение (Kotlin / Jetpack Compose); для
  быстрого подключения есть также встроенный веб‑клиент по QR‑коду.
- **Понятно на русском.** Диагностика ошибок с кодом и адресом, подтверждение нового устройства на ПК,
  тёмная/светлая тема, уведомления.

## Скачать

Готовые сборки — в [GitHub Releases](https://github.com/lokcal-dev/EasyLocalDrop/releases/latest).

| Платформа | Файл | Требования |
|---|---|---|
| Windows | `EasyLocalDrop.exe` | Windows 10/11 x64; .NET устанавливать не нужно (self‑contained, один файл) |
| Android | `EasyLocalDrop-1.1.4.apk` | Android 9+ (minSdk 28), arm64‑v8a; APK ~11 МБ |

Там же лежит `SHA256SUMS.txt` для проверки контрольных сумм. Сборки прикладываются к Release
автоматически из тега `v*.*.*` (см. [docs/RELEASE.md](docs/RELEASE.md)). APK подписан debug‑ключом —
этого достаточно для ручной установки и обновления поверх старых версий.

## Быстрый старт

1. Запустите `EasyLocalDrop.exe` на ПК. Он покажет QR‑код и адрес вида
   `http://192.168.x.x:17654/p/…`.
2. На телефоне откройте EasyLocalDrop и нажмите **«Сканировать QR»** (или введите IP компьютера
   вручную, порт по умолчанию `17654`). Можно навести камеру телефона на QR — откроется веб‑клиент.
3. Подтвердите устройство в окне на ПК («Подключить устройство?»). Готово.

ПК и телефон должны быть в одной Wi‑Fi/локальной сети. Если компьютер недоступен в списке —
проверьте, что он в той же сети, а брандмауэр/роутер не режет соединения между устройствами.

## Возможности

- **Файлы и текст в обе стороны.** Перетащите файлы в окно ПК или выберите их; текст вставьте в
  поле или отправьте из `.txt`. На телефоне — «Поделиться» из галереи и других приложений.
- **Папки с ПК на телефон.** Перетащите папку в окно или нажмите «Папка» — она упакуется в
  `ИмяПапки.zip` со структурой вложенных папок и придёт одним файлом. Исходная папка не меняется;
  «Убрать» в истории удаляет только временный архив.
- **Прогресс, скорость, ETA и отмена** с обеих сторон: отмена реально обрывает сокет и удаляет
  временные файлы; зависшие передачи отменяются через 45 с без прогресса.
- **Офлайн‑очередь на Android.** Если ПК выключен, текст или файл встаёт в очередь («Ждёт ПК») и
  уходит сам, когда ПК появляется в сети. Очередь переживает перезапуск приложения.
- **Уведомления и анимации.** На ПК — тост и анимация новой карточки; при свёрнутом окне — системный
  баллун и мигание в панели задач. Входящий текст на ПК автоматически копируется в буфер обмена
  (можно отключить), о чём сообщает тост/баллун с фрагментом текста.
- **Подключение без головной боли.** Одноразовый QR (живёт 3 минуты), подтверждение на ПК, ручной
  IP, несколько ПК на телефоне и несколько телефонов на ПК, поиск ПК в LAN.
- **Отключение.** На ПК: «Устройства → Отключить». На телефоне: «Настройки → Компьютер →
  Отключиться от ПК». При отключении с ПК телефон просто показывает «ПК отключил телефон» —
  без окна ошибки.
- **Темы:** тёмная, светлая или как в системе — на обеих платформах.
- **Сжатие фото (Android, по желанию).** «Без сжатия» (по умолчанию), «Сжимать» или «Авто» с
  порогом 1–200 МБ: JPEG quality 82, до 2560 px, EXIF/ориентация сохраняются.
- **Диагностика.** При ошибке — человеческий текст, код (`LD-CONN-*`, `LD-AUTH-*`, …) и кнопка
  «Скопировать диагностику» с IP, портом, временем и версией.

Подробнее — в [CHANGELOG.md](CHANGELOG.md).

## Безопасность и приватность

- Сервер слушает локальную сеть на `17654/tcp` (порт меняется в настройках). Приложение не
  обращается в интернет и не собирает телеметрию.
- Сессия — случайный токен в `HttpOnly`-cookie; в `state.json` хранятся только SHA‑256‑хеши.
  Изменяющие запросы требуют заголовок `X-LocalDrop-Client: web`.
- Новое устройство по умолчанию должен подтвердить пользователь на ПК. Подтверждение можно
  отключить в настройках. Устройство можно отозвать в любой момент.
- Трафик идёт по HTTP в локальной сети (без TLS) — не используйте EasyLocalDrop в недоверенных
  Wi‑Fi без VPN/изоляции клиентов. Подробнее — в [SECURITY.md](SECURITY.md).
- Исходники, принятые с телефона, удаляются с диска при удалении из истории; оригиналы,
  отправленные с ПК, не копируются.

## Сборка из исходников

Нужны Windows 10/11 x64, [.NET SDK 9](https://dotnet.microsoft.com/download/dotnet/9.0),
JDK 17 (например Temurin) и Android SDK: `platforms;android-34`, `build-tools;34.0.0`.
Gradle 8.9 идёт через wrapper в `android/`.

### Windows (WPF, .NET 9)

```powershell
# запустить из исходников
dotnet run --project src\LocalDrop.App\LocalDrop.App.csproj -c Release

# собрать один self-contained exe (~80 МБ)
dotnet publish src\LocalDrop.App\LocalDrop.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:DebugSymbols=false -o dist\EasyLocalDrop
```

Ядро — `src\LocalDrop.Core` (Kestrel, переводы, state, встроенный веб‑клиент), интерфейс —
`src\LocalDrop.App` (WPF, трей, темы, буфер обмена).

### Android (Kotlin / Jetpack Compose)

```powershell
cd android
.\gradlew.bat :app:testDebugUnitTest    # JVM + Robolectric
.\gradlew.bat :app:assembleDebug        # отладочный APK
.\gradlew.bat :app:assembleRelease      # release APK: app\build\outputs\apk\release\app-release.apk
```

На Linux/macOS — `./gradlew …`. Если Android SDK лежит не в стандартном месте, укажите путь в
`android/local.properties` (`sdk.dir=…`; файл в `.gitignore`).

### Тесты

| Что | Команда | Сейчас |
|---|---|---|
| Core API (Kestrel, загрузки, папки, auth) | `dotnet run --project tests\LocalDrop.Tests\LocalDrop.Tests.csproj -c Release` | 221/221 |
| WPF UI (окно, темы, кнопки, уведомления) | `dotnet build tests\LocalDrop.UiTests\LocalDrop.UiTests.csproj` → `dotnet tests\LocalDrop.UiTests\bin\Debug\net9.0-windows\LocalDrop.UiTests.dll` | 169/169 |
| Android JVM/Robolectric | `cd android; .\gradlew.bat :app:testDebugUnitTest` | 17/17 |

WPF UI‑тесты требуют рабочий стол Windows и свободный буфер обмена. В CI они запускаются
неблокирующим job'ом; основные проверки — Core‑тесты, сборка WPF и Android‑тесты.
E2E‑харнесс с Playwright (живой телефон/браузер) лежит локально и в репозиторий не входит.

CI — [.github/workflows/ci.yml](.github/workflows/ci.yml), релиз — [.github/workflows/release.yml](.github/workflows/release.yml).
Как выпускать версии — [docs/RELEASE.md](docs/RELEASE.md).

## Структура репозитория

```
src/LocalDrop.Core/      ядро: HTTP-сервер, передачи, state.json, встроенный веб-клиент
src/LocalDrop.App/       WPF-приложение: окно, трей, темы, уведомления
android/                 нативное Android-приложение (Kotlin, Compose)
tests/LocalDrop.Tests/   Core API-тесты
tests/LocalDrop.UiTests/ WPF UI-тесты
tests/LocalDrop.TestServer/ тестовый хост без WPF
tools/generate_app_icons.py  генератор иконок из icondrop.webp
docs/                    скриншоты и заметки по релизу
.github/                 CI, release workflow, шаблоны Issue
```

## Данные на ПК

- Настройки, история и лог: `%LOCALAPPDATA%\LocalDrop` (`settings.json`, `state.json`, `localdrop.log`).
- Папка хранения по умолчанию: `Документы\LocalDrop` (меняется в настройках; тексты — в `Texts`,
  временные ZIP папок — в `folder-archives`).
- Порт по умолчанию — `17654`, UDP‑поиск в LAN — `17655`.

## Поддержать автора

EasyLocalDrop — бесплатный проект без рекламы, подписок и телеметрии. Если он пригодился, можно
отблагодарить автора через [CloudTips](https://pay.cloudtips.ru/p/0c17d4c1) — принимает карты РФ и СБП.
Спасибо!

## Участие

Issues и pull request'ы приветствуются — см. [CONTRIBUTING.md](CONTRIBUTING.md). Если нашли
уязвимость, не пишите о ней в открытый Issue: используйте
[GitHub Security Advisories](https://github.com/lokcal-dev/EasyLocalDrop/security/advisories/new).

## Лицензия

[MIT](LICENSE) © EasyLocalDrop contributors.

В проекте используются шрифты IBM Plex Sans/Mono (SIL Open Font License 1.1 — тексты лицензий лежат
рядом со шрифтами), пакет [QRCoder](https://github.com/codebude/QRCoder) (MIT) и иконки в стиле
[Lucide](https://lucide.dev) (ISC).
