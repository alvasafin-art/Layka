# Подключение API для изображений

1. В мастере выберите «Через API», затем название сервиса и вставьте ключ. Для своего шлюза выберите совместимый формат или «Свой API» и вставьте адрес из его документации. Допустимы префикс и версия, например `https://service.example/team/v1`. Можно вставить полный URL операции Images.
2. Layka читает каталог без генерации. Включите переключатель рядом с нужной рекомендацией. Если в каталоге есть другие модели, откройте «Все модели». Можно найти запись по названию или ID, отфильтровать список по операциям и добавить несколько моделей.
3. Если каталога нет или описание модели неполное, в «Дополнительно» добавьте точный ID и проверьте формат API и роли. Ввод вручную работает после 404. Если 401/403 указывает на отказ в авторизации, проверьте ключ и права. При 429 повторите обновление позже.
4. Назначьте модели для нужных операций. Генерация, правка, апскейл и удаление фона назначаются отдельно. Одна модель может выполнять несколько ролей. Если обновление каталога пометило модель как недоступную, выберите совместимую замену в настройках ИИ.
5. Подтвердите настройки. Для второго сервиса добавьте отдельный профиль в разделе «Подключения». Там же можно заменить или удалить ключ, переименовать, отключить или удалить профиль.

### BetterToken

Выберите **BetterToken**, укажите ключ и включите `nano-banana-3`. Каталог всегда читается через `GET /v1/models` с авторизацией Bearer. В расширенных настройках можно выбрать формат Gemini для генерации. Смена формата в рамках одного подключения BetterToken сохраняет ключ и назначения.

Для этой модели общее обозначение семейства `openai` в списке моделей дополняется [документированными возможностями](https://docs.bettertoken.ai/en/model-updates/nano-banana). Конкретный список протоколов и запреты сервиса имеют приоритет. Для неизвестных моделей само обозначение семейства не подтверждает поддержку изображений.

## Как выглядит выбор модели

[Первый запуск](direct-image-api/direct-setup-ru-LightNeutral-ready.png) · [Поиск в каталоге при 125%](direct-image-api/direct-catalog-ru-125.png) · [Сохранённый профиль](direct-image-api/direct-profiles-ru-Classic.png)

В «Подключениях» переключатель добавляет модель в текущий профиль. Через «Изменить» можно проверить её роли. «Назначить для операций» открывает выбор моделей для конкретных задач. Для ручного ввода используйте «Ввести ID».

| Модель найдена | Модель выбрана |
| --- | --- |
| ![Рекомендация](direct-image-api/ux-toolbar-discovered.png) | ![После включения](direct-image-api/ux-toolbar-enabled.png) |

На снимках показан тестовый HTTP-сервис. Названия, перечень операций и цены в примерах зависят от ответа каталога.

## BetterToken

В списке сервисов выберите **BetterToken**, оставьте адрес `https://bettertoken.ai/v1`, вставьте ключ и выберите `nano-banana-3`. Layka сохраняет ID дословно. Обычные генерация и правка идут через OpenAI Images, расширенные операции используют Gemini `generateContent` на том же шлюзе при наличии соответствующих возможностей. Для нативной маски доступны 1K и 2K. Для апскейла выберите отдельную модель или локальный маршрут. [Начало работы](https://docs.bettertoken.ai/en/guides/sdk-examples), [модели Nano Banana](https://docs.bettertoken.ai/en/model-updates/nano-banana), [Gemini Images](https://docs.bettertoken.ai/en/api-reference/gemini-images-generations).

## Что обнаруживается

| Данные | Поведение |
| --- | --- |
| Каталог | Layka читает страницы доступного каталога. Подтверждённые графические модели могут попасть в рекомендации. Запись только с ID видна для ручного выбора. Текстовые модели исключаются из выбора. |
| Возможности | Layka учитывает объявленные протоколы, графические вход и выход, операции, маски и форматы результата. Явный запрет имеет приоритет над рекомендацией и ролью. Успешный ответ каталога подтверждает чтение списка. Право ключа на конкретную платную операцию зависит от аккаунта провайдера. |
| Настройки модели | Layka показывает поля, применимые к выбранному запросу, и их объявленные значения. Для числовых и перечислимых параметров проверяются тип, диапазон, шаг и допустимые варианты. Применимые настройки привязаны к профилю, модели и операции. |
| Обновление | При сетевом сбое используется сохранённая информация о добавленных моделях. Ранее добавленная модель, которая пропала из успешно загруженного списка, сохраняет запись и получает отметку о недоступности. |

## Профили сервисов

Контракты ниже проверяются локальными заглушками. Заглушка принимает URL, ключ с ожидаемой схемой авторизации и тело. Она возвращает один тестовый PNG. Именованные профили дополняют универсальные режимы в том же списке.

| Сервис | Базовый путь и формат генерации | Каталог и ограничения |
| --- | --- | --- |
| OpenAI | `api.openai.com/v1`, Bearer, Images → `data[].b64_json` | GET `/models`, GPT Image 2.5 и 2.6 по точным ID. [Image API](https://developers.openai.com/api/docs/guides/image-generation). |
| Google Gemini | `generativelanguage.googleapis.com/v1beta`, `x-goog-api-key`, Interactions / generateContent | GET `/models` с пагинацией. `predict` — другой контракт. [Модели](https://ai.google.dev/api/models), [генерация](https://ai.google.dev/gemini-api/docs/image-generation). |
| OpenRouter | `openrouter.ai/api/v1`, Bearer, POST `/images` → `data[].b64_json` | GET `/images/models`; карточка модели показывает возможности провайдеров. [Каталог и возможности](https://openrouter.ai/blog/tutorials/image-generation-models/). |
| BetterToken | `bettertoken.ai/v1`, Bearer, Images → `data[].b64_json` | GET `/models`, `supported_endpoint_types`, Gemini для специальных операций. [Контракт](https://docs.bettertoken.ai/en/api-reference/nano-banana). |
| Grok | `api.grok.com/v1`, Bearer, Images с `response_format=b64_json` | ID `grok-imagine-image-2.0`; профиль подтверждает генерацию. [Images](https://docs.grok.com/developers/rest-api-reference/inference/images). |
| BytePlus ModelArk | `ark.ap-southeast.bytepluses.com/api/v3`, Bearer, Images с `response_format=b64_json` | Точный ID Seedream из каталога или конфигурации аккаунта. [ModelArk Images](https://docs.byteplus.com/en/docs/ModelArk/image-generation-api). |
| AI/ML API | `api.aimlapi.com/v1`, Bearer, Images | `flux/schnell`; ответ содержит байты или результат на CDN. [FLUX Schnell](https://docs.aimlapi.com/api-references/image-models/flux/flux-schnell). |
| Recraft | `external.api.recraft.ai/v1`, Bearer, Images с `response_format=b64_json` | Растровые ID, например `recraftv4_1`; специализированные операции Recraft имеют отдельные запросы. [Справочник](https://www.recraft.ai/docs/api-reference/agents.md). |
| DeepInfra | `api.deepinfra.com/v1/openai`, Bearer, Images → `data[].b64_json` | FLUX Schnell, отдельно настраиваются размер и количество. [Image Generation](https://docs.deepinfra.com/apis/image-generation). |
| SiliconFlow | `api.siliconflow.cn/v1`, Bearer, Images → `images[].url` | Графический ID из сервиса. Проверен ответ со ссылкой на том же узле; загрузка с других узлов зависит от правил транспорта. [Images](https://api-docs.siliconflow.cn/docs/api/images-generations-post). |
| Selectel AI Router | `api.selectel.ru/aig/v1`, Bearer, Images | Selectel документирует путь генерации. Графический ID и доступ зависят от роутера. Заглушка использует синтетический ID и совместимый JSON. [Базовый URL и ключ](https://docs.selectel.ru/ai-router/quickstart/), [путь Images](https://docs.selectel.ru/ai-router/manage/data-masking/). |
| Polza AI | `polza.ai/api/v1`, Bearer, Images и Media | Явный профиль Polza, точные ID по каталогу. [Генерация Images](https://polza.ai/docs/api-reference/images/generations.md), [каталог](https://polza.ai/collections/image). |
| ProxyAPI | `api.proxyapi.ru/v1`, Bearer, Images → `data[].b64_json` | Например `qwen/qwen-image-3`. [Единый API](https://proxyapi.ru/docs/api-overview). |
| VseGPT | `api.vsegpt.ru/v1`, Bearer, Images | ID из каталога, например `dall-e-3`. [Документация API](https://vsegpt.ru/Docs/API/Code). |
| Yandex AI Studio | `ai.api.cloud.yandex.net/v1`, `Api-Key` и `OpenAI-Project`, Images → `data[].b64_json` | Для проекта добавьте `art://<папка>/aliceai-image-art-3.0`. Layka получает папку из ID. [Image Generation](https://aistudio.yandex.ru/en/docs/ai-studio/operations/generation/images-generation). |

## Ключи и маски

Подтверждение сохраняет ключ в Windows Credential Manager или в Linux Secret Service через `secret-tool`. Если системное хранилище недоступно, диалог предлагает продолжить с ключом до закрытия приложения. Существующий Linux-ключ читается из прежнего хранилища и переносится после успешной записи через Secret Service. Улучшение промптов с общим ключом обращается к тому же профилю. Смена адреса требует нового ключа. [Справка Secret Service](https://gnome.pages.gitlab.gnome.org/libsecret/secret-tool.html).

Для совместимого шлюза `mask_output` с `white_foreground` или `black_foreground` описывает отдельную маску `data[].mask`. Layka использует метку при обработке результата. У существующего fal BiRefNet V2 другой контракт. При `mask_only=true` он возвращает маску в `image.url`; при `output_mask=true` отдельная маска доступна в `mask_image.url`. [fal BiRefNet V2](https://fal.ai/models/fal-ai/birefnet/v2/api).

| Пункт исходного аудита | Регрессия и остаточные условия |
| --- | --- |
| 1.1 | Заглушки проверяют одинаковый ID модели у двух профилей с разными ключами, параметрами и ролями. Отдельно проверяется задержанный ответ отключённого запроса. |
| 1.3, каталог | Проверены страницы Gemini, судьба неизвестного ID и ограничения `predict`. У набора из 302 записей только подтверждённая графическая модель попадает в рекомендации. |
| 1.8 | В списке доступна явная Polza. Для полного адреса запроса проверяется удаление суффикса без удвоения пути. |
| 2.1 | У незавершённого ассистента отсутствует публичная точка входа. Улучшение промптов сохраняет действующую настройку отдельно. |
| 2.2 | Сценарии переноса и недоступности ключницы проверяются на изолированном файле и подставном адаптере. Тест системного хранилища Windows записывает и удаляет одноразовый тестовый ключ. |
