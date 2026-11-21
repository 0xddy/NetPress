vcl 4.1;

import std;

backend default {
    .host = "origin.internal";
    .port = "8080";
}

acl management {
    "127.0.0.1";
    "::1";
}

sub vcl_recv {
    if (req.http.host != "cdn.example.test") {
        return (synth(421, "Unknown CDN host"));
    }

    if (req.method == "BAN") {
        if (client.ip !~ management || req.http.Authorization != "Bearer REPLACE_WITH_PURGE_TOKEN" ||
            req.url != "/" || req.http.X-NetPress-Purge-Scope != "static") {
            return (synth(403, "Forbidden"));
        }

        if (req.http.X-NetPress-Purge-Path) {
            if (req.http.X-NetPress-Purge-Path !~ "^/(media|_themes|_plugins|_content)/[a-zA-Z0-9._/%~:@+,-]+$") {
                return (synth(400, "Invalid static path"));
            }
            if (std.ban("obj.http.X-NetPress-Host == cdn.example.test && obj.http.X-NetPress-Path == " +
                        req.http.X-NetPress-Purge-Path)) {
                return (synth(200, "Static path cleared"));
            }
        } else if (std.ban("obj.http.X-NetPress-Host == cdn.example.test")) {
            return (synth(200, "Site static cache cleared"));
        }
        return (synth(503, "BAN rejected"));
    }

    if ((req.method != "GET" && req.method != "HEAD") ||
        req.url !~ "(?i)^/(media|_themes|_plugins|_content)/[^?]+\.(css|js|mjs|jpe?g|png|webp|avif|gif|svg|ico|woff2?|ttf|otf|mp4|webm|mp3|ogg|pdf)(\?|$)") {
        return (synth(404, "Static asset required"));
    }

    # 此域名和路径只供源站公开静态资产使用。保留查询和 Accept 协商。
    unset req.http.Cookie;
    unset req.http.Authorization;
    set req.http.X-NetPress-Host = req.http.host;
    set req.http.X-NetPress-Path = regsub(req.url, "\?.*$", "");
}

sub vcl_backend_fetch {
    set bereq.http.Host = "site.example.test";
}

sub vcl_backend_response {
    # Varnish 的内置逻辑仍处理 no-store、private、Set-Cookie、Accept/编码变体与 TTL。
    if (beresp.status != 200 || beresp.http.Cache-Control !~ "(?i)\bpublic\b" ||
        beresp.http.Content-Type ~ "(?i)^(text/html|application/problem\+json)") {
        set beresp.uncacheable = true;
        return (deliver);
    }
    set beresp.http.X-NetPress-Host = bereq.http.X-NetPress-Host;
    set beresp.http.X-NetPress-Path = bereq.http.X-NetPress-Path;
    if (bereq.http.X-NetPress-Path ~ "\.(woff|woff2|ttf|otf)$") {
        set beresp.http.Access-Control-Allow-Origin = "*";
    }
}

sub vcl_deliver {
    if (obj.hits > 0) {
        set resp.http.X-Cache = "HIT";
    } else {
        set resp.http.X-Cache = "MISS";
    }
    unset resp.http.X-NetPress-Host;
    unset resp.http.X-NetPress-Path;
}
