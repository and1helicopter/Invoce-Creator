using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using PdfSharp.Fonts;

namespace InvoiceCreator.Mobile;

/// <summary>Почта по токену, который уже выдал телефон: new PhoneMailbox(token).</summary>
class PhoneMailbox(string token) : GmailBase
{
    public override bool IsConnected => true;
    public override bool NeedsClientFile => false;
    public override Task Connect(string? clientFile) => Task.CompletedTask;
    public override Task Disconnect() => Task.CompletedTask;

    protected override async Task<T> Call<T>(Func<GmailService, Task<T>> action)
    {
        using var service = new GmailService(new BaseClientService.Initializer
            { HttpClientInitializer = GoogleCredential.FromAccessToken(token), ApplicationName = "Invoice Creator" });
        try { return await action(service); }
        catch (System.Net.Http.HttpRequestException) { throw new UserException(L.T("Нет связи с Gmail. Проверьте интернет.")); }
    }
}

/// <summary>Arial на Android нет: вместо него Liberation Sans с теми же размерами букв.</summary>
class Fonts(Android.Content.Res.AssetManager assets) : IFontResolver
{
    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new("sans");

    public byte[] GetFont(string faceName)
    {
        using var source = assets.Open("LiberationSans-Regular.ttf");
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }
}
