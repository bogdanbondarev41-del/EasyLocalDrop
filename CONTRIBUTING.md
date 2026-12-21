# Как помочь проекту

Спасибо, что заглянули! EasyLocalDrop — небольшой локальный инструмент, поэтому Issues и PR
приветствуются, но без бюрократии.

## Нашли баг или есть идея

Откройте Issue (шаблоны уже лежат в `.github/ISSUE_TEMPLATE`). Для бага пригодятся:

- версия ПК (`EasyLocalDrop.exe` → Настройки → внизу) и Android (Настройки → внизу);
- версия Windows / Android и модель телефона;
- что делали и что ожидали увидеть;
- диагностика из окна ошибки (кнопка «Скопировать диагностику») — в ней IP, порт, код и время.
  Перед публикацией в Issue при желании замените локальный IP на `192.168.0.0`.

## Сборка и тесты

Нужны Windows 10/11 x64, .NET SDK 9, JDK 17 и Android SDK (platform 34, build-tools 34.0.0).
Подробности — в [README](README.md#сборка-из-исходников).

```powershell
# Core API (Windows, без GUI)
dotnet run --project tests/LocalDrop.Tests/LocalDrop.Tests.csproj -c Release

# WPF UI (нужен рабочий стол и свободный буфер обмена)
dotnet build tests/LocalDrop.UiTests/LocalDrop.UiTests.csproj
dotnet tests/LocalDrop.UiTests/bin/Debug/net9.0-windows/LocalDrop.UiTests.dll

# Android
cd android
.\gradlew.bat :app:testDebugUnitTest :app:assembleDebug :app:assembleRelease
```

Перед PR прогоните хотя бы Core-тесты и Android unit-тесты; для правок XAML/UI — и WPF UI-тесты.

## Стиль

- Язык интерфейса и сообщений — русский, дружелюбный и без канцелярита.
- Не меняйте публичные HTTP-маршруты и формат `state.json` без нужды; если добавили поле — оно
  должно иметь разумное значение по умолчанию (старые `state.json` должны читаться).
- Одна логическая правка — один PR. В описании PR: что и зачем, как проверяли.

## Что не стоит присылать

- Секреты, токены, содержимое `%LOCALAPPDATA%\LocalDrop`, личные файлы из истории передач.
- Сгенерированные артефакты (`bin/`, `obj/`, `dist/`, `*.apk`, скриншоты E2E) — они в `.gitignore`.
