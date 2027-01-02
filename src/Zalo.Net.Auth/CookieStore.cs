// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Zalo.Net.Contracts;

namespace Zalo.Net.Auth;

internal sealed class SerializedCookie
{
    public string? Key { get; set; }
    public string? Name { get; set; }
    public string? Value { get; set; }
    public string? Domain { get; set; }
    public string? Path { get; set; }
    public bool Secure { get; set; }
    public bool HttpOnly { get; set; }
    public DateTime? Expires { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<SerializedCookie>))]
[JsonSerializable(typeof(Dictionary<string, object>))]
[JsonSerializable(typeof(Dictionary<string, object?>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(object))]
internal partial class AuthJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Wraps a <see cref="CookieContainer"/> with serialization compatible with tough-cookie JSON.
/// </summary>
public sealed class CookieStore
{
    private readonly CookieContainer _jar = new();
    private readonly Lock _lock = new();
    private static readonly ConditionalWeakTable<ZaloSessionMaterial, CookieStore> s_materialCache = new();

    /// <summary>
    /// Gets or creates a cached, thread-safe <see cref="CookieStore"/> for the specified session material.
    /// Eliminates repetitive JSON deserialization across tool calls and keeps session cookies synchronized.
    /// </summary>
    public static CookieStore ForMaterial(ZaloSessionMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        return s_materialCache.GetValue(material, static m => FromJson(m.CookiesJson));
    }

    /// <summary>
    /// Associates <paramref name="material"/> with an existing <see cref="CookieStore"/> in the session cache.
    /// </summary>
    public static void BindMaterial(ZaloSessionMaterial material, CookieStore store)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(store);
        s_materialCache.AddOrUpdate(material, store);
    }

    /// <summary>
    /// Returns whether a <c>zpw_sek</c> token value is non-empty and not the <c>EXPIRED</c> sentinel.
    /// </summary>
    public static bool IsValidZpwSek(string? value)
        => !string.IsNullOrWhiteSpace(value)
        && !string.Equals(value.Trim(), "EXPIRED", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the underlying <see cref="CookieContainer"/>.
    /// </summary>
    public CookieContainer Container => _jar;

    /// <summary>
    /// Gets the active non-expired <c>zpw_sek</c> session token from the cookie jar, if present.
    /// </summary>
    public string? GetEffectiveZpwSek()
    {
        lock (_lock)
        {
            return this.GetEffectiveZpwSekLocked();
        }
    }

    /// <summary>
    /// Seeds a <c>zpw_sek</c> session token across both <c>.zalo.me</c> and <c>.zaloapp.com</c> domains.
    /// </summary>
    public void SeedZpwSek(string? zpwSek)
    {
        if (!IsValidZpwSek(zpwSek))
        {
            return;
        }

        lock (_lock)
        {
            this.SeedZpwSekLocked(zpwSek!.Trim());
        }
    }

    private string? GetEffectiveZpwSekLocked()
    {
        string? effective = null;
        foreach (Cookie c in _jar.GetAllCookies())
        {
            if (c.Expired || !string.Equals(c.Name, "zpw_sek", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsValidZpwSek(c.Value))
            {
                effective = c.Value.Trim();
            }
        }

        return effective;
    }

    private void SeedZpwSekLocked(string trimmedSek)
    {
        try
        {
            _jar.Add(new Uri("https://chat.zalo.me"), new Cookie("zpw_sek", trimmedSek, "/", ".zalo.me")
            {
                Secure = true,
                HttpOnly = true,
            });
            _jar.Add(new Uri("https://wpa.zaloapp.com"), new Cookie("zpw_sek", trimmedSek, "/", ".zaloapp.com")
            {
                Secure = true,
                HttpOnly = true,
            });
        }
        catch { /* ignore invalid cookie state */ }
    }

    /// <summary>
    /// Adds Set-Cookie response header strings to the cookie container using RFC-6265 single-header parsing.
    /// </summary>
    public void AddCookies(string url, IEnumerable<string> setCookieHeaders)
    {
        ArgumentNullException.ThrowIfNull(setCookieHeaders);

        Uri requestUri = new(url);
        lock (_lock)
        {
            foreach (string header in setCookieHeaders)
            {
                this.AddSingleSetCookieLocked(requestUri, header);
            }

            if (this.GetEffectiveZpwSekLocked() is { } sek)
            {
                this.SeedZpwSekLocked(sek);
            }
        }
    }

    private void AddSingleSetCookieLocked(Uri requestUri, string header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return;
        }

        string[] parts = header.Split(';');
        string nameValue = parts[0].Trim();
        int eqIdx = nameValue.IndexOf('=', StringComparison.Ordinal);
        if (eqIdx <= 0)
        {
            return;
        }

        string name = nameValue[..eqIdx].Trim();
        string value = nameValue[(eqIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        string? domainAttr = null;
        string path = "/";
        bool secure = false;
        bool httpOnly = false;
        bool isExpired = false;
        DateTime? expiresUtc = null;

        for (int i = 1; i < parts.Length; i++)
        {
            string attr = parts[i].Trim();
            if (attr.Length == 0)
            {
                continue;
            }

            int attrEq = attr.IndexOf('=', StringComparison.Ordinal);
            if (attrEq < 0)
            {
                if (string.Equals(attr, "Secure", StringComparison.OrdinalIgnoreCase))
                {
                    secure = true;
                }
                else if (string.Equals(attr, "HttpOnly", StringComparison.OrdinalIgnoreCase))
                {
                    httpOnly = true;
                }
                continue;
            }

            string attrName = attr[..attrEq].Trim();
            string attrVal = attr[(attrEq + 1)..].Trim();

            if (string.Equals(attrName, "Domain", StringComparison.OrdinalIgnoreCase))
            {
                domainAttr = attrVal;
            }
            else if (string.Equals(attrName, "Path", StringComparison.OrdinalIgnoreCase))
            {
                path = string.IsNullOrEmpty(attrVal) ? "/" : attrVal;
            }
            else if (string.Equals(attrName, "Max-Age", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(attrVal, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long maxAge))
            {
                if (maxAge <= 0)
                {
                    isExpired = true;
                }
                else
                {
                    expiresUtc = DateTime.UtcNow.AddSeconds(maxAge);
                }
            }
            else if (string.Equals(attrName, "Expires", StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.TryParse(attrVal, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsedExpires))
            {
                expiresUtc = parsedExpires.UtcDateTime;
                if (parsedExpires <= DateTimeOffset.UtcNow)
                {
                    isExpired = true;
                }
            }
        }

        if (string.Equals(name, "zpw_sek", StringComparison.OrdinalIgnoreCase) && !IsValidZpwSek(value))
        {
            isExpired = true;
        }

        Uri targetUri;
        string cookieDomain;
        if (!string.IsNullOrWhiteSpace(domainAttr))
        {
            string cleanDomain = domainAttr.Trim().TrimStart('.');
            if (string.IsNullOrEmpty(cleanDomain))
            {
                return;
            }

            bool sameTree = requestUri.Host.Equals(cleanDomain, StringComparison.OrdinalIgnoreCase)
                || requestUri.Host.EndsWith("." + cleanDomain, StringComparison.OrdinalIgnoreCase);
            bool bothZalo = IsZaloDomain(requestUri.Host) && IsZaloDomain(cleanDomain);
            if (!sameTree && !bothZalo)
            {
                return;
            }

            targetUri = new Uri($"https://{cleanDomain}/");
            cookieDomain = "." + cleanDomain;
        }
        else
        {
            targetUri = new Uri($"{requestUri.Scheme}://{requestUri.Host}/");
            cookieDomain = requestUri.Host;
        }

        foreach (Cookie existing in _jar.GetAllCookies())
        {
            if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.Domain.TrimStart('.'), cookieDomain.TrimStart('.'), StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.Path, path, StringComparison.Ordinal))
            {
                existing.Expired = true;
            }
        }

        if (isExpired)
        {
            return;
        }

        try
        {
            Cookie cookie = new(name, value, path, cookieDomain)
            {
                Secure = secure,
                HttpOnly = httpOnly,
            };
            if (expiresUtc.HasValue)
            {
                cookie.Expires = expiresUtc.Value;
            }
            _jar.Add(targetUri, cookie);
        }
        catch { /* ignore invalid cookie state */ }
    }

    private static bool IsZaloDomain(string host)
        => host.Equals("zalo.me", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".zalo.me", StringComparison.OrdinalIgnoreCase)
        || host.Equals("zaloapp.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".zaloapp.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the Cookie header string for the given URL.
    /// </summary>
    public string GetCookieHeader(string url)
    {
        lock (_lock)
        {
            return _jar.GetCookieHeader(new Uri(url));
        }
    }

    /// <summary>
    /// Gets a combined Cookie header containing all cookies stored in the container.
    /// </summary>
    public string GetAllCookiesHeader()
    {
        lock (_lock)
        {
            Dictionary<string, string> ordered = new(StringComparer.OrdinalIgnoreCase);
            List<string> keys = [];
            foreach (Cookie c in _jar.GetAllCookies())
            {
                if (c.Expired || string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Value))
                {
                    continue;
                }

                if (string.Equals(c.Name, "zpw_sek", StringComparison.OrdinalIgnoreCase) && !IsValidZpwSek(c.Value))
                {
                    continue;
                }

                if (!ordered.ContainsKey(c.Name))
                {
                    keys.Add(c.Name);
                }
                ordered[c.Name] = c.Value;
            }

            if (this.GetEffectiveZpwSekLocked() is { } sek)
            {
                if (!ordered.ContainsKey("zpw_sek"))
                {
                    keys.Add("zpw_sek");
                }
                ordered["zpw_sek"] = sek;
            }

            System.Text.StringBuilder sb = new();
            foreach (string key in keys)
            {
                if (sb.Length > 0)
                {
                    _ = sb.Append("; ");
                }
                _ = sb.Append(key).Append('=').Append(ordered[key]);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Serializes cookies to tough-cookie compatible JSON format.
    /// </summary>
    public string ToJson()
    {
        lock (_lock)
        {
            List<SerializedCookie> list = [];
            foreach (Cookie c in _jar.GetAllCookies())
            {
                list.Add(new SerializedCookie
                {
                    Key = c.Name,
                    Name = c.Name,
                    Value = c.Value,
                    Domain = c.Domain,
                    Path = c.Path,
                    Secure = c.Secure,
                    HttpOnly = c.HttpOnly,
                    Expires = c.Expires == DateTime.MinValue ? null : c.Expires,
                });
            }
            return JsonSerializer.Serialize(list, AuthJsonContext.Default.ListSerializedCookie);
        }
    }

    /// <summary>
    /// Restores a CookieStore from a tough-cookie JSON string.
    /// </summary>
    public static CookieStore FromJson(string json)
    {
        CookieStore store = new();
        List<SerializedCookie> cookies = JsonSerializer.Deserialize(json, AuthJsonContext.Default.ListSerializedCookie) ?? [];
        foreach (SerializedCookie c in cookies)
        {
            string name = c.Key ?? c.Name ?? "";
            if (c.Expires.HasValue && c.Expires.Value < DateTime.UtcNow)
            {
                continue;
            }
            if (string.Equals(name, "zpw_sek", StringComparison.OrdinalIgnoreCase) && !IsValidZpwSek(c.Value))
            {
                continue;
            }

            string rawDomain = c.Domain ?? "chat.zalo.me";
            string hostDomain = rawDomain.StartsWith('.') ? rawDomain[1..] : rawDomain;
            string cookieDomain = rawDomain.StartsWith('.') ? rawDomain : $".{rawDomain}";
            string url = $"https://{hostDomain}";
            try
            {
                Cookie cookie = new(name, c.Value ?? "", c.Path ?? "/", cookieDomain)
                {
                    Secure = c.Secure,
                    HttpOnly = c.HttpOnly,
                };
                if (c.Expires.HasValue)
                {
                    cookie.Expires = c.Expires.Value;
                }
                store._jar.Add(new Uri(url), cookie);
            }
            catch { /* skip invalid cookies */ }
        }
        if (store.GetEffectiveZpwSek() is { } sek)
        {
            store.SeedZpwSek(sek);
        }
        return store;
    }
}
