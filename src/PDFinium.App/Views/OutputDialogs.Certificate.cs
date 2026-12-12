using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace PDFinium.App.Views;

/// <summary>Where a certificate signature goes.</summary>
public enum CertificateWhere
{
    Field,
    Page,
    Invisible,
}

/// <summary>
/// The certificate (one on this computer by its place in the list, or a .pfx file and its
/// password), where the signature goes, and what it says.
/// </summary>
public sealed record CertificateSignChoice(int? Certificate, string? File, string Password, CertificateWhere Where, string? Field, string Reason, string Location, bool Picture);

public static partial class OutputDialogs
{
    public static async Task<CertificateSignChoice?> AskCertificateSignAsync(Window owner, IReadOnlyList<string> certificates, IReadOnlyList<string> emptyFields,
        int currentPage, bool hasPicture)
    {
        CertificateSignChoice? result = null;
        var window = Frame("Sign with a Certificate");

        var onComputer = new RadioButton { GroupName = "from", Content = "A Certificate on This Computer", IsChecked = certificates.Count > 0, IsEnabled = certificates.Count > 0 };
        var list = new ComboBox { ItemsSource = certificates, SelectedIndex = certificates.Count > 0 ? 0 : -1, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = certificates.Count > 0, Margin = new Thickness(28, 0, 0, 0) };
        var fromFile = new RadioButton { GroupName = "from", Content = "A Certificate File (.pfx or .p12)", IsChecked = certificates.Count == 0 };
        var file = new TextBox { PlaceholderText = "No file chosen", IsReadOnly = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = new Button { Content = Words(FluentIcons.Common.Icon.FolderOpen, "Choose File") };
        var password = new TextBox { PasswordChar = '•', PlaceholderText = "The file's password", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(28, 0, 0, 0) };
        var fileRow = new DockPanel { Children = { browse, file }, Margin = new Thickness(28, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Thickness(8, 0, 0, 0);

        var inField = new RadioButton { GroupName = "where", Content = "In an Empty Signature Field", IsChecked = emptyFields.Count > 0, IsVisible = emptyFields.Count > 0 };
        var fields = new ComboBox { ItemsSource = emptyFields, SelectedIndex = emptyFields.Count > 0 ? 0 : -1, HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = emptyFields.Count > 0, Margin = new Thickness(28, 0, 0, 0) };
        var onPage = new RadioButton { GroupName = "where", Content = $"A Box at the Bottom Right of This Page ({currentPage + 1})", IsChecked = emptyFields.Count == 0 };
        var invisible = new RadioButton { GroupName = "where", Content = "Invisible (Listed in Readers' Signature Panels)" };
        var picture = new CheckBox { Content = "Show My Kept Signature Beside the Details", IsChecked = hasPicture, IsVisible = hasPicture };

        var reason = new TextBox { PlaceholderText = "Such as: I approve this document", HorizontalAlignment = HorizontalAlignment.Stretch };
        var location = new TextBox { PlaceholderText = "Such as: New York", HorizontalAlignment = HorizontalAlignment.Stretch };

        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.Certificate, "Sign");
        void Refresh()
        {
            ok.IsEnabled = onComputer.IsChecked == true ? list.SelectedIndex >= 0 : (file.Text ?? "").Length > 0;
            picture.IsEnabled = invisible.IsChecked != true;
        }

        list.SelectionChanged += (_, _) => onComputer.IsChecked = true;
        password.GotFocus += (_, _) => fromFile.IsChecked = true;
        fields.SelectionChanged += (_, _) => inField.IsChecked = true;
        foreach (var radio in new[] { onComputer, fromFile, inField, onPage, invisible })
        {
            radio.IsCheckedChanged += (_, _) => Refresh();
        }

        browse.Click += async (_, _) =>
        {
            var picked = await window.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Choose a certificate file",
                AllowMultiple = false,
                FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("Certificate files") { Patterns = ["*.pfx", "*.p12"], AppleUniformTypeIdentifiers = ["com.rsa.pkcs-12"] }],
            });
            if (picked.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault() is { } path)
            {
                file.Text = path;
                fromFile.IsChecked = true;
                password.Focus();
                Refresh();
            }
        };
        ok.Click += (_, _) =>
        {
            var where = inField.IsChecked == true ? CertificateWhere.Field : invisible.IsChecked == true ? CertificateWhere.Invisible : CertificateWhere.Page;
            result = new CertificateSignChoice(
                onComputer.IsChecked == true ? list.SelectedIndex : null,
                onComputer.IsChecked == true ? null : file.Text,
                password.Text ?? "",
                where,
                where == CertificateWhere.Field ? fields.SelectedItem as string : null,
                reason.Text ?? "",
                location.Text ?? "",
                picture.IsChecked == true && where != CertificateWhere.Invisible);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        Refresh();

        window.Content = Layout("Sign with a Certificate",
            Hint("A certificate signature shows who signed and proves the file hasn't changed since. Signing saves the file and adds the signature to its end.", 1),
            Head("Certificate"),
            onComputer, list,
            certificates.Count == 0 ? Hint("No certificates for signing were found on this computer.", 0.75) : new Panel(),
            fromFile, fileRow, password,
            Head("Where"),
            inField, fields, onPage, invisible, picture,
            Head("Reason"), reason,
            Head("Location"), location,
            Hint("Changes saved later are added after the signature; readers then show that the file changed after signing.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }
}
