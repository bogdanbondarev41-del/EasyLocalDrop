# Релиз на GitHub

## Один раз при создании репозитория

1. Создайте **публичный** репозиторий `EasyLocalDrop` у себя на GitHub (без README/LICENSE —
   они уже в проекте).
2. Из корня проекта:

   ```powershell
   git remote add origin https://github.com/bogdanbondarev41-del/EasyLocalDrop.git
   git push -u origin main
   ```

3. В настройках репозитория (About): описание
   `Локальная передача файлов и текста между Windows и Android по Wi-Fi` и topics
   `windows android wpf kotlin local-network file-transfer lan`.

CI (`github/workflows/ci.yml`) запустится на push в `main` и на каждый PR.

## Обычный релиз

1. Поднимите версии в трёх местах:
   - `src/LocalDrop.App/LocalDrop.App.csproj` → `<Version>`;
   - `src/LocalDrop.Core/LocalDropHost.cs` → `LocalDropHost.Version`;
   - `android/app/build.gradle.kts` → `versionName` и `versionCode` (+1).
2. Допишите раздел в `CHANGELOG.md`.
3. Прогоните тесты (см. README) и обновите `HANDOFF.md` (он не публикуется).
4. Закоммитьте изменения и поставьте тег:

   ```powershell
   git add -A
   git commit -m "release: v1.2.4 / android 1.1.5"
   git tag v1.2.4
   git push
   git push origin v1.2.4
   ```

Workflow `release.yml` на теге `v*.*.*` соберёт:
- `EasyLocalDrop.exe` — self-contained single-file x64 (WPF);
- `EasyLocalDrop-<android versionName>.apk` — release APK (arm64-v8a, debug-подпись);
и прикрепит их к GitHub Release. Черновик Release с заметками создаётся автоматически.

## Что не коммитится

`dist/`, `.test-run/`, `HANDOFF.md`, `tests/ui/` (локальный Playwright-харнесс), `android/local.properties`
и всё, что перечислено в `.gitignore`. Артефакты распространяются только через Releases.

## Android-подпись

Сейчас release-APK подписан debug-ключом из `~/.android/debug.keystore` — этого достаточно для
установки вручную и обновления поверх предыдущих версий. Для Google Play понадобится собственный
keystore и секреты в GitHub Actions.
