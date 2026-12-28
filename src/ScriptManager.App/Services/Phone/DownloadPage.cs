using System.Net;
using ScriptManager.Core.Localization;

namespace ScriptManager.App.Services.Phone;

/// <summary>What a phone's browser shows at the PC's address: the phone app, and how to connect it.</summary>
internal static class DownloadPage
{
    /// <param name="web">Whether this PC also has the page that needs no app.</param>
    public static string For(string address, AppLanguage language, bool web)
    {
        string T(string key) => WebUtility.HtmlEncode(Loc.Get(key, language));
        var app = File.Exists(PhoneApp.FilePath) ? "/ok-mobile.apk" : PhoneApp.Site; // Built without the app, this PC has none to give.
        var version = PhoneApp.Version is { } known ? $"<p>{WebUtility.HtmlEncode(known)}</p>" : string.Empty;
        return $$"""
            <!DOCTYPE html><html lang="{{language.ToCode()}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>OK-Mobile</title><style>
            body{margin:0;background:#1f4fd6;color:#fff;font:17px/1.6 "Noto Sans SC","PingFang SC","Microsoft YaHei UI",sans-serif}
            main{max-width:460px;margin:auto;padding:40px 24px}img{width:112px;display:block;border-radius:26px}h1{font-size:32px;line-height:1.2;margin:16px 0 4px}p{margin:0;opacity:.8}
            a{display:block;margin:24px 0;padding:18px;border-radius:18px;background:#fff;color:#17389a;font-size:19px;font-weight:700;text-align:center;text-decoration:none}
            ol{padding-left:22px;margin:0}li{margin:10px 0}b{font-size:20px}
            footer{margin-top:32px;font-size:14px;opacity:.8}footer p{margin:0 0 12px;opacity:1;font-size:17px}footer a{display:inline;margin:0;padding:0;background:none;color:inherit;font:inherit;text-decoration:underline}</style>
            <main><img src="/icon.png" alt=""><h1>OK-Mobile</h1>{{version}}<a href="{{app}}">{{T("Phone_PageDownload")}}</a>
            <ol><li>{{T("Phone_PageStep1")}}</li><li>{{T("Phone_PageStep2")}}</li>
            <li>{{T("Phone_PageStep3")}} <b>{{WebUtility.HtmlEncode(address)}}</b></li></ol>
            <footer>{{(web ? $"<p><a href=\"/\">{T("Phone_PageWeb")}</a></p>" : string.Empty)}}{{T("Phone_PageSource")}} <a href="{{ViewModels.AboutViewModel.GitHubUrl}}">GitHub</a> · AGPL-3.0</footer></main></html>
            """;
    }
}
