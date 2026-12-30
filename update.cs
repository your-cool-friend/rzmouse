// Finds and downloads the newest release on GitHub. Only used when the user asks for it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

sealed class Release
{
    public Version Version;
    public string Url, Sha256;
}

static class Updater
{
    const string LatestUrl = "https://api.github.com/repos/your-cool-friend/rzmouse/releases/latest";
    const string FileName = "rzmouse-tray.exe";

    public static bool IsNewer(Release release)
    {
        // Compare like with like: a tag such as v1.2.0 has no fourth number.
        return release.Version > new Version(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
    }

    public static Release Latest()
    {
        string json = Encoding.UTF8.GetString(Get(LatestUrl));
        try
        {
            var fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            Release release = new Release();
            release.Version = new Version(((string)fields["tag_name"]).TrimStart('v'));
            foreach (Dictionary<string, object> asset in (IEnumerable)fields["assets"])
                if ((string)asset["name"] == FileName)
                {
                    release.Url = (string)asset["browser_download_url"];
                    release.Sha256 = ((string)asset["digest"]).Replace("sha256:", "");
                    return release;
                }
        }
        catch (Exception) { } // not the expected format
        throw new Exception("Could not read the release on GitHub.");
    }

    public static byte[] Download(Release release)
    {
        byte[] file = Get(release.Url);
        using (SHA256 sha = SHA256.Create())
            if (!BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "")
                .Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new Exception("The download was damaged. Try again.");
        return file;
    }

    static byte[] Get(string url)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; // off by default here; GitHub requires it
        try
        {
            using (WebClient client = new Client())
                return client.DownloadData(url);
        }
        catch (WebException)
        {
            throw new Exception("Could not reach GitHub. Try again later.");
        }
    }

    sealed class Client : WebClient
    {
        protected override WebRequest GetWebRequest(Uri address)
        {
            HttpWebRequest request = (HttpWebRequest)base.GetWebRequest(address);
            request.UserAgent = "rzmouse"; // GitHub rejects requests without one
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            return request;
        }
    }
}
