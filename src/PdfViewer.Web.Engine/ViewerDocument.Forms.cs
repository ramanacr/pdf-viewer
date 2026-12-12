using PdfEngine.Vector.Forms;
using PdfEngine.Vector.Services;

namespace PdfViewer.Web.Engine;

/// <summary>The kinds of form field the embed API lists (push buttons and signatures are not listed).</summary>
public enum ViewerFieldType { Text, CheckBox, Radio, ComboBox, ListBox }

/// <summary>
/// A form field of the current revision, for the host page: its full name, value(s) and default
/// (/DV), options as (export value, display text), and the pages of its widgets (hidden ones too).
/// Names and texts are the document's, untrusted.
/// </summary>
public sealed record ViewerFieldInfo(
    string Name, ViewerFieldType Type, IReadOnlyList<string> Values, string DefaultValue,
    IReadOnlyList<(string Export, string Display)> Options, IReadOnlyList<string> States,
    bool ReadOnly, bool Required, bool Multiline, bool Password, int MaxLength, bool MultiSelect, bool Editable,
    string? Tooltip, IReadOnlyList<int> Pages);

public sealed partial class ViewerDocument
{
    /// <summary>The form's fields as the current revision has them, in the document's order (none without a form).</summary>
    public async Task<IReadOnlyList<ViewerFieldInfo>> GetFormFieldsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            PdfAcroForm? form;
            try
            {
                form = PdfAcroForm.Read(_document);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return []; // a damaged form is shown as drawn, not filled
            }
            if (form == null) return [];
            var result = new List<ViewerFieldInfo>(form.Fields.Count);
            foreach (var f in form.Fields)
            {
                ViewerFieldType? type = f.Kind switch
                {
                    PdfFormFieldKind.Text => ViewerFieldType.Text,
                    PdfFormFieldKind.CheckBox => ViewerFieldType.CheckBox,
                    PdfFormFieldKind.RadioGroup => ViewerFieldType.Radio,
                    PdfFormFieldKind.ComboBox => ViewerFieldType.ComboBox,
                    PdfFormFieldKind.ListBox => ViewerFieldType.ListBox,
                    _ => null,
                };
                if (type == null) continue;
                var states = f.Widgets.Select(w => w.OnState).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
                var pages = f.Widgets.Select(w => w.PageNumber).Where(p => p >= 1).Distinct().Order().ToList();
                string value = f.Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioGroup && f.Value.Length == 0 ? "Off" : f.Value;
                result.Add(new ViewerFieldInfo(f.FullName, type.Value,
                    f.Kind == PdfFormFieldKind.ListBox ? f.Values : [value], f.DefaultValue, f.Options, states,
                    f.IsReadOnly, f.IsRequired, f.IsMultiline, f.IsPassword, f.MaxLength, f.IsMultiSelect, f.IsEditableCombo,
                    string.IsNullOrEmpty(f.Tooltip) ? null : f.Tooltip, pages));
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The form data of the current revision as XFDF (ISO 19444-1), as the Windows viewer exports it.</summary>
    public async Task<string> ExportFormXfdfAsync(string? href, CancellationToken cancellationToken = default)
    {
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PdfFormService.ExportXfdf(_document, href);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The form data of the current revision as FDF (ISO 32000-2, 12.7.8).</summary>
    public async Task<byte[]> ExportFormFdfAsync(string? href, CancellationToken cancellationToken = default)
    {
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PdfFormService.ExportFdf(_document, href);
        }
        finally
        {
            _gate.Release();
        }
    }
}
