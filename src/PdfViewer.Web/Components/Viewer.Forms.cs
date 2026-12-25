using Microsoft.AspNetCore.Components;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Annotations;
using PdfViewer.Web.Engine.Embed;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// Form filling: an input over each widget of a fillable field (text, check box, radio button,
/// combo box, list box). A value goes to the edit session, which checks it as the Android app
/// does (read-only fields, /MaxLen, the field's options), and the engine writes it with the
/// field's appearance and recalculates the calculated fields (formats and simple calculations as
/// the desktop does, without running the document's JavaScript); the page is then drawn again
/// from the document.
/// </summary>
public sealed partial class Viewer
{
    private IReadOnlyList<ViewerFormWidget> _formWidgets = [];
    private ILookup<int, ViewerFormWidget> _formWidgetsByPage = Array.Empty<ViewerFormWidget>().ToLookup(w => w.Page);

    private bool CanFillForms => _session?.CanFillForms == true;

    private void SetFieldValue(ViewerFormWidget w, IReadOnlyList<string> values)
    {
        if (_session is not { } session || !session.CanFillForms) return;
        if (session.SetFieldValue(w, values, out var refusal))
        {
            _ = CommitFieldAsync(session, w.Name, w.Kind == ViewerFormKind.ListBox);
        }
        else if (refusal != null)
        {
            _status = T(refusal);
            StateHasChanged();
        }
    }

    /// <summary>Writes a value the reader set; once it is written (not refused), the host page hears of it.</summary>
    private async Task CommitFieldAsync(ViewerEditSession session, string name, bool list)
    {
        await CommitEditsAsync();
        if (_session != session || session.ValueOf(name) is not { } value) return;
        Emit(EmbedEvents.FormFieldValueChanged, w =>
        {
            w.WriteString("name", name);
            if (list)
            {
                w.WriteStartArray("value");
                foreach (string v in value) w.WriteStringValue(v);
                w.WriteEndArray();
            }
            else
            {
                w.WriteString("value", value.Count > 0 ? value[0] : "");
            }
        });
    }

    // ---------------------------------------------------------------- the host page's form APIs

    /// <summary>The form APIs' calls (getFormAPIs); null for a method that is not one of them.</summary>
    private async Task<string?> AnswerFormCallAsync(EmbedCall call, ViewerDocument doc)
    {
        int id = call.RequestId;
        if (call.Method is not (EmbedMethod.GetFormFields or EmbedMethod.SetFormFieldValues or EmbedMethod.ResetForm
            or EmbedMethod.ExportFormData or EmbedMethod.ImportFormData)) return null;
        if (_session is not { } session)
            return EmbedProtocol.Error(id, EmbedErrors.NoDocument, "No document is open.");
        bool writes = call.Method is EmbedMethod.SetFormFieldValues or EmbedMethod.ResetForm or EmbedMethod.ImportFormData;
        if (writes && !session.CanFillForms)
            return EmbedProtocol.Error(id, EmbedErrors.NotAllowed, session.ReadOnly || !_config.EnableFormFilling
                ? "Form filling is off: set enableFormFilling: true, and do not open the file with hasReadOnlyAccess."
                : doc.EditRestriction ?? "This document does not allow form filling.");
        // The values a reader or an earlier call set are written first: the answer has them, and the calculations they cause.
        if (!session.IsCurrent) await CommitEditsAsync();
        if (_session != session) return EmbedProtocol.Error(id, EmbedErrors.NoDocument, "The document was closed.");
        switch (call.Method)
        {
            case EmbedMethod.GetFormFields:
                return EmbedProtocol.Ok(id, EmbedFormJson.Fields(await doc.GetFormFieldsAsync()));
            case EmbedMethod.ExportFormData:
                switch (call.FormFormat)
                {
                    case EmbedFormJson.Format.Json:
                    {
                        string json = EmbedFormJson.Data(await doc.GetFormFieldsAsync());
                        return EmbedProtocol.Ok(id, w => w.WriteStringValue(json));
                    }
                    case EmbedFormJson.Format.Fdf:
                    {
                        byte[] fdf = await doc.ExportFormFdfAsync(_fileName);
                        if (_session != session) return EmbedProtocol.Error(id, EmbedErrors.NoDocument, "The document was closed.");
                        // The bytes go beside the reply, transferred, as getAttachmentBuffer's do.
                        CanvasInterop.EmbedPostBytes(EmbedProtocol.Ok(id, null), fdf);
                        return "";
                    }
                    default:
                    {
                        string xfdf = await doc.ExportFormXfdfAsync(_fileName);
                        return EmbedProtocol.Ok(id, w => w.WriteStringValue(xfdf));
                    }
                }
            case EmbedMethod.ResetForm:
            {
                IReadOnlyList<string> changed;
                try
                {
                    changed = session.ResetFields(call.FieldNames);
                }
                catch (ViewerAnnotationException ex)
                {
                    return EmbedProtocol.Error(id, EmbedErrors.InvalidArgument, "resetForm: " + ex.Message);
                }
                return await WriteFormValuesAsync(session, id, changed, null);
            }
            case EmbedMethod.SetFormFieldValues:
            {
                ViewerFieldUpdate update;
                try
                {
                    update = session.SetFieldValues(call.FieldValues!, strict: true);
                }
                catch (ViewerAnnotationException ex)
                {
                    return EmbedProtocol.Error(id, EmbedErrors.InvalidArgument, "setFieldValues: " + ex.Message);
                }
                return await WriteFormValuesAsync(session, id, update.Changed, null);
            }
            case EmbedMethod.ImportFormData:
            {
                ViewerFieldUpdate update;
                try
                {
                    update = session.SetFieldValues(EmbedFormJson.Read(call.Bytes ?? []), strict: false);
                }
                catch (FormatException ex)
                {
                    return EmbedProtocol.Error(id, EmbedErrors.InvalidArgument, "importFormData: " + ex.Message);
                }
                catch (ViewerAnnotationException ex)
                {
                    return EmbedProtocol.Error(id, EmbedErrors.InvalidArgument, "importFormData: " + ex.Message);
                }
                return await WriteFormValuesAsync(session, id, update.Changed, update);
            }
        }
        return null;
    }

    /// <summary>
    /// Writes the values a form call set, then answers with the fields changed (and, for an import,
    /// those skipped). A value the form's own validation refuses goes back, and the call rejects.
    /// </summary>
    private async Task<string> WriteFormValuesAsync(ViewerEditSession session, int id, IReadOnlyList<string> changed, ViewerFieldUpdate? import)
    {
        if (changed.Count > 0)
        {
            var result = await CommitEditsAsync();
            if (_session != session) return EmbedProtocol.Error(id, EmbedErrors.NoDocument, "The document was closed.");
            if (result.Failed is { } failed) return EmbedProtocol.Error(id, EmbedErrors.ViewerError, failed);
            if (result.Refused is { } refused) return EmbedProtocol.Error(id, EmbedErrors.InvalidArgument, refused);
        }
        return EmbedProtocol.Ok(id, w =>
        {
            w.WriteStartObject();
            WriteNames(w, "changed", changed);
            if (import != null)
            {
                WriteNames(w, "unknownFields", import.Unknown);
                WriteNames(w, "refusedFields", import.Refused.Select(r => r.Name).ToList());
            }
            w.WriteEndObject();
        });

        static void WriteNames(System.Text.Json.Utf8JsonWriter w, string key, IReadOnlyList<string> names)
        {
            w.WriteStartArray(key);
            foreach (string n in names) w.WriteStringValue(n);
            w.WriteEndArray();
        }
    }

    private void OnFieldChange(ViewerFormWidget w, ChangeEventArgs e)
    {
        switch (e.Value)
        {
            case string[] many: SetFieldValue(w, many); break;
            case string one: SetFieldValue(w, [one]); break;
            case bool on: SetFieldValue(w, [on ? w.OnState ?? "Yes" : "Off"]); break;
        }
    }

    private void ToggleField(ViewerFormWidget w) => SetFieldValue(w, [w.ToggleValue]);

    /// <summary>The input's text size in CSS pixels: about the field's height, as Acrobat's auto size.</summary>
    private string FieldFontSize(ViewerFormWidget w) =>
        Px(Math.Clamp((w.Multiline ? 12 : w.Rect.Height * 0.62) * _zoom * CssPerPoint, 6, 40));

    private static string FieldLabel(ViewerFormWidget w) => w.Tooltip.Length > 0 ? w.Tooltip : w.Name;
}
