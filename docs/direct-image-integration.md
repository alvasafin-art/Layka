# Совместная проверка PR #3 и #4

Исходники настройки — `18f71158c0535b5670cf389bf80ffe6fb5c609ac`. Рантайм из PR #4 — `155f3bf1cacc8577508d0fcbec493863202bb8c6`. Временный коммит проверки — `d218532e563abe351feb2443b99b84c358bfb291`. Он остался в локальной интеграционной копии. [PR #3](https://github.com/alvasafin-art/Layka/pull/3), [PR #4](https://github.com/alvasafin-art/Layka/pull/4).

Трёхстороннее объединение этих версий затрагивает общие части API, параметры и выбор моделей. Патч ниже восстанавливает проверенное дерево из результата `git merge-tree`. Применение проверено в отдельном индексе. Документация и патч в дальнейшем коммите PR #3 не входят в проверяемые исходники.

Запустите из клона с двумя полученными ветками. Команды PowerShell создают отдельную временную рабочую копию. Скопируйте патч из ветки PR #3 до запуска.

```powershell
$setup = '18f71158c0535b5670cf389bf80ffe6fb5c609ac'
$runtime = '155f3bf1cacc8577508d0fcbec493863202bb8c6'
$patch = (Resolve-Path docs/direct-image-integration.patch).Path
git worktree add --detach ../layka-direct-api-review $setup
Set-Location ../layka-direct-api-review
git merge --no-commit --no-ff $runtime
# Git обнаружит пересечения. Сверяем базовое дерево перед применением.
$initial = (git merge-tree --write-tree $setup $runtime)[0]
if ($initial -ne '250d099d2a13fdbfa138d85d7bc779466ba86e42') {
    throw "Unexpected merge tree $initial"
}
git read-tree $initial
git apply --cached --unidiff-zero --check $patch
if ($LASTEXITCODE -ne 0) { throw 'Patch check failed' }
git apply --cached --unidiff-zero $patch
if ($LASTEXITCODE -ne 0) { throw 'Patch failed' }
if ((git write-tree) -ne '36da57b5f953fc5316c42795a8da3d6f7a2358aa') {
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
| Применение | Результат проходит проверку формата и применяется к исходному холсту. Undo восстанавливает состояние до операции. |

Сервисные запросы в приёмочном прогоне получают ответы от заглушек.
