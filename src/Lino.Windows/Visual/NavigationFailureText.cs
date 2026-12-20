namespace Lino.Windows;

internal static class NavigationFailureText
{
    // These are WebView2 WebErrorStatus names. Keep the raw status in
    // TabPageState; only the error panel adds localized presentation.
    internal static string Format(string status, bool chinese)
    {
        var explanation = status switch
        {
            "HostNameNotResolved" => ("The website's address could not be found.", "无法解析此网站的地址。"),
            "Timeout" => ("The website took too long to respond.", "等待网站响应超时。"),
            "Disconnected" => ("The network connection was lost.", "网络连接已断开。"),
            "CannotConnect" or "ServerUnreachable" => ("The website could not be reached.", "无法连接到此网站。"),
            "ConnectionAborted" or "ConnectionReset" => ("The connection ended before the page could load.", "网页加载完成前，连接已中断。"),
            "ErrorHttpInvalidServerResponse" => ("The website sent an invalid response.", "网站返回的响应无效。"),
            "RedirectFailed" => ("The website's redirect could not be completed.", "无法完成网站的重定向。"),
            "CertificateCommonNameIsIncorrect" or "CertificateExpired" or "ClientCertificateContainsErrors" or
            "CertificateRevoked" or "CertificateIsInvalid" => ("The secure connection stopped because a certificate could not be verified.", "由于证书未能通过验证，安全连接已停止。"),
            "ValidAuthenticationCredentialsRequired" => ("The website requires authentication.", "此网站需要身份验证。"),
            "ValidProxyAuthenticationRequired" => ("The proxy requires authentication.", "此代理需要身份验证。"),
            "Unknown" or "UnexpectedError" => ("WebView2 could not finish loading the page.", "WebView2 未能完成网页加载。"),
            // Initialization, route-policy and other errors already carry a
            // diagnostic. Do not replace or misclassify their detail.
            _ => default
        };
        if (explanation.Item1 is null) return status;
        return chinese
            ? $"{explanation.Item2}\nWebView2 错误代码：{status}"
            : $"{explanation.Item1}\nWebView2 error code: {status}";
    }
}
