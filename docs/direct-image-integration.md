# Совместная проверка PR #3 и #4

Исходники [PR #3](https://github.com/alvasafin-art/Layka/pull/3) — `cdaa6ce90fbfe102724b9d831f84cbe22636499d`, [PR #4](https://github.com/alvasafin-art/Layka/pull/4) — `e92672150623e752f85ec48803c28cc7220b5b29`. Коммит с обновлённым патчем и инструкцией идёт следом за исходниками в PR #3.

Обе ветки основаны на main. Патч объединяет общие части API, сохраняет выбор BetterToken · Gemini в обоих селекторах и привязку параметров к профилю. Он применяется только к указанной паре версий и порядку веток. Стили редактора из PR #2 в это дерево не входят.

Запустите из клона с двумя полученными ветками. Команды PowerShell создают отдельную временную рабочую копию. Скопируйте патч из ветки PR #3 до запуска.

```powershell
$setup = 'cdaa6ce90fbfe102724b9d831f84cbe22636499d'
$runtime = 'e92672150623e752f85ec48803c28cc7220b5b29'
$patch = (Resolve-Path docs/direct-image-integration.patch).Path
git worktree add --detach ../layka-direct-api-review $setup
Set-Location ../layka-direct-api-review
git merge --no-commit --no-ff $runtime
# Git обнаружит пересечения. Сверяем базовое дерево перед применением.
$initial = (git merge-tree --write-tree $setup $runtime)[0]
if ($initial -ne '7fb469b689665d3733ba7bba8db514fa85bf5edc') {
    throw "Unexpected merge tree $initial"
}
git read-tree $initial
git apply --cached --unidiff-zero --check $patch
if ($LASTEXITCODE -ne 0) { throw 'Patch check failed' }
git apply --cached --unidiff-zero $patch
if ($LASTEXITCODE -ne 0) { throw 'Patch failed' }
if ((git write-tree) -ne 'fdd0b2cf5df119e40ca14f28a80557fc78e5cdd6') {
    throw 'Resolved tree differs from the tested tree'
}
git checkout-index --all --force
git diff --cached --check
dotnet build Layka.slnx
dotnet test Layka.slnx --no-build -m:1
```

Для тестов выбора используйте закреплённые модели и MediaPipe из шагов `Fetch ...` в CI. Целевой набор включает `DirectApiSetupTests`, `DirectApiProviderContractTests`, `DirectImageEditTests`, `GeminiImageTests`, `ImageConnectionTests` и сценарии первого запуска.

| Проверка | Ожидаемый результат |
| --- | --- |
| Профили с одинаковым ID | Заголовок и адрес каждого HTTP-запроса соответствуют выбранному профилю. Параметры привязаны к исходному `CatalogScope`. |
| BetterToken NB3 | Одна отправка на Images для обычного запроса, нативный Gemini для маски 1K/2K, альфы, слоёв или SVG в поддерживаемых режимах, блокировка апскейла до POST. |
| Другой шлюз | Префикс пути и буквальный ID сохранены. Протокол выбирается по объявлениям этого профиля. |
| Отдельная маска | PNG маски преобразуется в выделение с нужной полярностью. Служебная метка `mask_output` остаётся в каталоге. |
| Отключение и запрет | Явный запрет и отключение профиля блокируют отправку. Удаление профиля требует явного нового выбора. |
| Загрузка результата | GET результата отправляется отдельным клиентом без заголовка авторизации. |
| Применение | Результат проходит проверку формата и применяется к исходному холсту. Undo восстанавливает состояние до операции. |

Сервисные запросы в приёмочном прогоне получают ответы от заглушек.
