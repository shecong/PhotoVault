using System.Net;
using System.Net.Http.Json;
using Pandre.Core;
using PhotoVault;

// Synthetic responses only. Never send a real password, read user accounts or log request values.
static class BaiduChallengeTests
{
    static void Require(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Baidu challenge: " + step);
    }

    sealed class Service(byte[] picture, int finalCode, bool issue) : HttpMessageHandler
    {
        public int Posts, Images;
        static HttpResponseMessage Json(object body, params string[] cookies)
        {
            var res = new HttpResponseMessage { Content = JsonContent.Create(body) };
            foreach (var cookie in cookies) res.Headers.TryAddWithoutValidation("Set-Cookie", cookie);
            return res;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            Require(uri.Host == "pan.baidu.com" && uri.Scheme == "https", "wrong origin");
            var cookies = req.Headers.TryGetValues("Cookie", out var raw)
                ? raw.SelectMany(x => x.Split(';', StringSplitOptions.TrimEntries)).ToArray() : [];
            Require(!cookies.Any(s => s.StartsWith("SBOXTKN=")), "unverified grant reused");
            switch (uri.AbsolutePath)
            {
                case "/api/gettemplatevariable":
                    Require(cookies.SequenceEqual(["normal=fake"]), "unexpected initial state");
                    return Json(new { errno = 0, result = new { bdstoken = "fixture" } }, "session_a=one; Path=/; Secure");
                case "/sbox/auth/unlockbox":
                    Posts++;
                    Require(cookies.Contains("normal=fake") && cookies.Contains("session_a=one"), "lost setup cookie");
                    if (Posts == 1)
                        return Json(new { errno = -20 }, "flow=begin; Path=/; Secure", "SBOXTKN=invalid; Path=/; Secure");
                    var form = await req.Content!.ReadAsStringAsync(ct);
                    Require(Posts == 2 && Images == 2 && form.Contains("vcode_str=id2") &&
                        form.Contains("vcode_input=synthetic"), "wrong pairing or additional submit");
                    Require(cookies.Contains("flow=latest2") && !cookies.Contains("flow=latest1") &&
                        !cookies.Any(c => c.StartsWith("limited=")), "missing image update or incorrect path");
                    return issue ? Json(new { errno = finalCode }, "SBOXTKN=issued; Path=/; HttpOnly; Secure") :
                        Json(new { errno = finalCode });
                case "/api/getcaptcha":
                    Require(cookies.Contains(Images == 0 ? "flow=begin" : "flow=latest1"), "lost challenge cookie");
                    return Json(new { errno = 0, vcode_str = $"id{Images + 1}", vcode_img = $"/genimage?test{Images + 1}" },
                        "flow=image; Path=/; Secure", "limited=only; Path=/genimage; Secure");
                case "/genimage":
                    Require(cookies.Contains("flow=image") && cookies.Contains("limited=only"), "image lost state");
                    Images++;
                    var image = new HttpResponseMessage { Content = new ByteArrayContent(picture) };
                    image.Headers.TryAddWithoutValidation("Set-Cookie", $"flow=latest{Images}; Path=/; Secure");
                    return image;
                default:
                    throw new InvalidOperationException("Unexpected request");
            }
        }
    }

    public static async Task Verify(byte[] png)
    {
        foreach (var (code, issue) in new[] { (0, true), (0, false), (-20, true), (26, true), (-6, false) })
        {
            var handler = new Service(png, code, issue);
            using var drive = (BaiduPrivateDrive)PrivateDrive.Create(PanProvider.Baidu, "normal=fake", default, default, handler);
            var diagnostic = drive.ExplainFailure(new HttpRequestException("private-data", null, HttpStatusCode.BadGateway));
            Require(diagnostic.Contains("502") && !diagnostic.Contains("private-data"), "unsafe diagnostic");
            drive.PromptCaptcha = async (load, ct) =>
            {
                await load(ct);
                await load(ct);
                return "synthetic";
            };
            try
            {
                await drive.Unlock("sample", default);
                Require(code == 0 && issue, "incorrect grant");
            }
            catch (PrivateSpaceException ex)
            {
                Require((code == 0 && !issue) || (code != 0 && ex.Code == code && ex.Message.Contains("提交验证码")),
                    "wrong diagnostic stage");
                Require(drive.Lifetime.IsCancellationRequested, "failed login not locked");
            }
            Require(handler.Posts == 2 && handler.Images == 2, "unexpected request count");
        }
        Console.WriteLine("PASS Baidu per-attempt cookies, challenge replacement, second response and grant isolation.");
    }
}
