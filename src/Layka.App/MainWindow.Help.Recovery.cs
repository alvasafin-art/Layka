using Avalonia.Controls;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App;

public sealed partial class MainWindow
{
    internal sealed record Resolution(string Text, string Action, int Page = 6, string? Field = null, bool Fallback = false);

    // Diagnose the selected route, never infer a provider limitation from an empty picker.
    internal Resolution ExplainOperation(AiTaskKind task, string? reason)
    {
        var direct = DirectImageFor(task);
        var api = direct is { Route: ImageGenerationRoute.DirectApi };
        var profile = "image:" + direct?.Connection?.Id;
        var choose = T("Выбрать модель","Choose model");
        var check = T("Проверить подключение","Check connection");
        var model = T("Настроить модель","Configure model");
        Resolution Server(string text) => new(text, check, 0, "server");
        bool Has(string code) => reason?.Contains(code, StringComparison.OrdinalIgnoreCase) == true;
        bool Message(string code) => Has(code) || Has(Locale.T(code));
        if (reason == "Make a selection first.")
            return new(T("Выделите область, которую хотите изменить.","Select the area you want to edit."), T("Выбрать инструмент","Select tool"), -1);
        if (!settings.ExternalModelsEnabled)
            return new(T("Внешние модели отключены. Включите их в настройках операций.","External models are off. Enable them in Operations."),T("Открыть операции","Open operations"));
        if (reason == MaskSizeWarning)
            return new(T("Для правки с маской выберите «Авто», 1K или 2K.","For masked edits choose Auto, 1K or 2K."),T("Изменить размер","Change size"), -2);
        if (task == AiTaskKind.Harmonize && (Has("Select the subject first") || Has("subject fills the image")))
            return new(T("Выделите объект на снимке или поместите его отдельным слоем над фоном.",
                "Select the object in your image or place it on a separate layer above the background."),T("Выбрать инструмент","Select tool"),-1);
        if (Has("different aspect ratio") || Has("соотношением сторон"))
            return new(T("Модель изменила пропорции. Правка не применена, исходник сохранён.","The model changed the aspect ratio. Your original was kept."),choose);
        if (Message("The image API balance or spending limit is insufficient.") || Has("insufficient credits") || Has("HTTP 402"))
            return new(T("Недостаточно средств или достигнут лимит расходов сервиса.","Insufficient balance or service spending limit reached."),choose);
        if (Has("HTTP 413") || Has("HTTP 422") || Message("The image API rejected an unsupported or invalid parameter."))
            return new(T("Сервис отклонил параметры изображения. Проверьте размер и формат.","The service rejected the image settings. Check the size and format."),T("Проверить параметры","Review settings"),-2);
        if (Has("HTTP 429"))
            return new(T("Достигнут лимит запросов. Попробуйте позже или выберите другую модель.","Request limit reached. Try later or choose a different model."),choose);
        if (Has("out of memory") || Has("недостаточно видеопамяти"))
            return new(T("Недостаточно памяти для обработки. Попробуйте меньшее разрешение.","Not enough memory. Try a lower resolution."),T("Изменить размер","Change size"), -2);
        if (Has("Comfy.org API key"))
            return new(T("Для этой модели нужен ключ Comfy.org.","This model needs a Comfy.org key."),T("Добавить ключ","Add key"),0,"key");
        if (Has("missing nodes") || Has("missing models") || Has("отсутствуют узлы"))
            return new(T("Проверьте узлы и файлы модели для выбранного workflow в ComfyUI.","Check the nodes and model files for this ComfyUI workflow."),T("Открыть модели","Open models"),1);
        if (settings.HiddenImageModels.Count > 0 && !HasPanelModels(task) && PanelModels(task, true).FirstOrDefault() is { } hidden)
        {
            var address = hidden.Direct == null ? aiTasks.ConnectedServerUrl ?? settings.ComfyServerUrl : "";
            var key = ImageOperationModels.VisibilityKey(address,hidden.SelectionKey);
            return new(T("Подходящая модель скрыта в списке.","A compatible model is hidden."), T("Показать настройки","Review visibility"),1,"visibility:" + key);
        }
        if (!api && !HasPanelModels(task) && ImageApiConnection.All(settings) is [var only] &&
            aiTasks.ConnectionState == ComfyConnectionState.Disconnected)
        {
            if (!only.Enabled) return new(T("Подключение отключено.","The connection is disabled."), check,5,"image:" + only.Id);
            var draft = DirectImageGenerator.For(settings,task).OnConnection(only) with { Route = ImageGenerationRoute.DirectApi };
            var names = ImageOperationModels.ApiCatalog(settings,draft);
            if (names.Count == 1)
            {
                direct = draft with { ApiModel = names.Keys.Single() };
                api = true;
                profile = "image:" + only.Id;
                reason = direct.Availability(task, aiReferences.Count);
            }
        }
        if (api && direct != null)
        {
            if (direct.MissingConnection) return new(T("Сохранённое подключение удалено. Выберите другое для этой операции.","The saved connection was removed. Select another for this operation."),choose);
            if (direct.ConnectionDisabled) return new(T("Выбранное подключение отключено.","The selected connection is disabled."),check,5,profile);
            if (Has("image API key") || Has("refused the credentials") || Has("model access") || Has("HTTP 401") || Has("HTTP 403"))
                return new(Has("Add the image API key") ? T("Добавьте ключ для выбранного подключения.","Add a key for the selected connection.") :
                    T("Проверьте ключ и доступ к выбранной модели.","Check the key and access to this model."),T("Проверить ключ","Check key"),5,profile);
            if (string.IsNullOrWhiteSpace(direct.Model)) return new(T("Для этой операции не выбрана модель.","No model is assigned to this operation."),choose);
            var fields = direct.AdvertisedParameters;
            var role = ImageModelCapabilities.ForTask(task);
            bool? supported;
            try { supported = ImageModelCapabilities.Supports(direct.Api, direct.Model,
                fields == null ? null : new(fields, StringComparer.Ordinal), role); }
            catch (FormatException) { return new(T("Проверьте адрес API.", "Check the API address."), check, 5, profile); }
            if (supported == false)
                return new(T("По данным сервиса, модель не поддерживает эту операцию.","The provider reports that the model does not support this operation."),choose);
            var configured = fields?.GetValueOrDefault(ImageApiCatalog.ConfiguredRoles);
            if (role == ImageModelRoles.Edit && (configured != null && !ImageModelCapabilities.ReadRoles(configured).HasFlag(role)
                || ImageOperationModels.GenerationOnly(settings, direct)?.Contains(direct.Model) == true))
                return new(T($"Для «{direct.Model}» отключено редактирование. Проверьте назначение модели.",
                    $"Editing is disabled for {direct.Model}. Review its roles."),model,5,profile);
            if (aiReferences.Count > 0 && direct.Contract(task, true) == null && direct.Contract(task, false) != null)
                return new(T("Эта модель не принимает образцы для выбранной операции.","This model cannot use references for this operation."),choose);
            if (direct.Contract(task) == null)
                return supported == null ? new(T("Не удалось подтвердить поддержку операции. Проверьте каталог и назначение модели.",
                    "Support could not be verified. Review the catalog and model roles."),model,5,profile)
                    : new(T("Для этой операции нужен другой формат входных данных.","This operation needs a different input format."),choose);
        }
        if (Has("at most six reference images"))
            return new(T($"Модель принимает до 6 образцов. Сейчас добавлено {aiReferences.Count}.",
                $"This model accepts up to 6 references. You added {aiReferences.Count}."), T("Показать образцы","Show references"), -4);
        if (direct == null && aiTasks.ConnectionState == ComfyConnectionState.Error)
            return Server(T("ComfyUI не отвечает. Проверьте адрес и убедитесь, что сервер запущен.","ComfyUI is not responding. Check its address and make sure it is running."));
        if (direct is { Route: ImageGenerationRoute.LocalCodex } && Has("CLI"))
            return new(T("Проверьте путь к исполняемому файлу Codex CLI.","Check the path to the Codex CLI executable."),check,11);
        if (!HasPanelModels(task) && !api && ImageApiConnection.All(settings).Count == 0 && aiTasks.ConnectionState == ComfyConnectionState.Disconnected)
            return new(T("Подключите модель или установите её на компьютер.","Connect a model or install one locally."),T("Настроить ИИ","Set up AI"),0);
        return new(T("Для этой операции проверьте модель и её назначение.","Check the model assigned to this operation."),choose,Fallback:true);
    }

    private void ResolveOperation(AiTaskKind task, Resolution fix)
    {
        switch (fix.Page)
        {
            case -1: SelectTool(Tool.Marquee); break;
            case -4: OpenToolbarPrompt(task,false); aiReferenceHost.BringIntoView(); break;
            case -2 when EditorTask == task: _ = ShowAiAdvanced(); break;
            default: _ = ShowAiSettings(fix.Page < 0 ? 6 : fix.Page, fix.Field, task); break;
        }
    }

    private bool TryGuideOperation()
    {
        if (!OnScreen(aiOperationChoice) && !OnScreen(aiConnectModels)) return false;
        var task = EditorTask;
        var reason = AiAvailability(task).Reason;
        if (reason == null && HasPanelModels(task)) return false;
        var key = task + "|" + reason;
        if (lastProblem != key)
        {
            lastProblem = key;
            GuideFailure(task, reason);
        }
        return true;
    }

    private void GuideFailure(AiTaskKind task, string? reason)
    {
        if (session == null || ActiveTutorial != null || !IsActive || !IsEnabled) return;
        var owner = session;
        if (ToolbarBusy) return;
        var fix = ExplainOperation(task, reason);
        if (reason != null && HasPanelModels(task) && fix.Fallback) return;
        var anchor = new Control?[] { aiConnectModels, aiOperationChoice, aiToggle, documentBar }.FirstOrDefault(OnScreen);
        if (anchor == null) return;
        var onComposer = aiComposer.IsVisible;
        PresentHelp(anchor, Locale.T(ShortTask(task)), fix.Text, fix.Action, () =>
        {
            if (session == owner) ResolveOperation(task, fix);
        }, false, () => session == owner && (!onComposer || aiComposer.IsVisible) && (fix.Page != -1 || owner.Selection == null));
    }
}
