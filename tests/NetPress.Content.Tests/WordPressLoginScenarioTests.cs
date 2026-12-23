using System.Buffers.Binary;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Identity;
using NetPress.Plugins.WordPressLogin;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>WordPress 登录兼容插件互操作场景：以 WordPress 官方 PHP 生成的真实 <c>$P$</c> 与 <c>$wp$2y$</c> 向量验证核验、原地升级与停用卸载兼容。</summary>
public sealed class WordPressLoginScenarioTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 由官方 wordpress:7.1.3 镜像 PHP（class-phpass.php 与 wp-includes/pluggable.php）直接生成的独立测试向量。
    // 含空格向量由底层 PasswordHash::HashPassword / hash_hmac + password_hash 对原文生成（跳过 wp_hash_password 的 trim），用于验证校验侧不擅自 Trim。
    private const string PhpassShortHash = "$P$BMxTdr3d63h3hFG8mu7Pcad1JOXWaZ/";
    private const string PhpassCjkHash = "$P$BK4VsU.LCyFs/n7lw0ha4cBaBMeLW..";
    private const string PhpassSpacesHash = "$P$B5lQ4S7hgGINrKtVdjYzwxxi3By7B11";
    private const string Phpass4096Hash = "$P$BdZ/ZSDHQxhx11Mx/6/G1yWt96uOav/";

    private const string Wp10ShortHash = "$wp$2y$10$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.";
    private const string Wp10SpacesHash = "$wp$2y$10$.qYwvYesoOWrwokki.sZleb1cAcDvvai8qRSKe5ptU8oTlDjqU9VC";
    private const string Wp12CjkHash = "$wp$2y$12$f5yaW9qWTmD7FP70BEX.iulJQ3NHboqgwsTz/AW9mZkqtgtuOG4UC";
    private const string Wp10LongHash = "$wp$2y$10$BNuvgYKgs8OMAsX9cLkR5eUuPebUUGuyjKOx97P4EweyB0T1OxA4G";
    private const string Wp4096Hash = "$wp$2y$10$nUw3MZdPxI33RubqvVl24uLzatBug9ag4lTIOYCqmQ1PbOB.KX2BO";

    // 绕开 WordPress 长度检查由 PHP 底层算法生成的超长边界向量（与 4097 字节 ASCII / 4098 字节中文明文实际匹配），用于验证 4096 UTF-8 字节上限生效而非假绿灯
    private const string Phpass4097OverLimitHash = "$P$BOver4097BRYBj9CkFdmAEKKy0eAuW0";
    private const string PhpassCjk4098OverLimitHash = "$P$BCjk40989uZhLx3y4Dup2qaawwhktO0";
    private const string Wp4097OverLimitHash = "$wp$2y$10$bWjBWpzPLFwIqkXGpUqUO.h9iNsYxiIdhhnhQasAH7L03RejUdNiy";
    private const string WpCjk4098OverLimitHash = "$wp$2y$10$B4Hqo.MB/s0U9AtqIGrEmuVY8Vj1AkJGGFgjclZUFQ7LKjb3WUACW";

    [Fact]
    public async Task 真实WordPress密码向量核验原地升级与卸载后登录()
    {
        // 1. 直接核验 9 组 WordPress PHP 生成的真实向量
        var password4096 = new string('x', 4096);
        var password4097 = new string('x', 4097);
        var passwordCjkOver4096Bytes = new string('中', 1366); // 4098 UTF-8 字节
        var longPassword = new string('A', 72) + "TAIL-999";

        Assert.True(WordPressPasswordVerifier.VerifyPhpass(PhpassShortHash, "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(PhpassShortHash, "12346"));
        Assert.True(WordPressPasswordVerifier.VerifyPhpass(PhpassCjkHash, "密码测试"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(PhpassCjkHash, "密码错试"));
        Assert.True(WordPressPasswordVerifier.VerifyPhpass(PhpassSpacesHash, " 1234 "));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(PhpassSpacesHash, "1234"));
        Assert.True(WordPressPasswordVerifier.VerifyPhpass(Phpass4096Hash, password4096));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(Phpass4097OverLimitHash, password4097));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(PhpassCjk4098OverLimitHash, passwordCjkOver4096Bytes));

        Assert.True(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10ShortHash, "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10ShortHash, "12346"));
        Assert.True(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10SpacesHash, " 1234 "));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10SpacesHash, "1234"));
        Assert.True(WordPressPasswordVerifier.VerifyWpBcrypt(Wp12CjkHash, "测试密码12"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp12CjkHash, "测试密码13"));
        Assert.True(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10LongHash, longPassword));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10LongHash, new string('A', 72) + "TAIL-000"));
        Assert.True(WordPressPasswordVerifier.VerifyWpBcrypt(Wp4096Hash, password4096));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp4097OverLimitHash, password4097));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(WpCjk4098OverLimitHash, passwordCjkOver4096Bytes));

        // 畸形密文与空输入安全拒绝（不抛异常）
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(null!, "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass("", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass(PhpassShortHash, null!));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass("$P$short", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass("$P$!123456789012345678901234567890", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyPhpass("$P$B密码5678901234567890123456789012", "12345"));

        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(null!, "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt(Wp10ShortHash, null!));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$10$short", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$00$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$03$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$99$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$aa$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$10XI1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW.", "12345"));
        Assert.False(WordPressPasswordVerifier.VerifyWpBcrypt("$wp$2y$10$I1awL9QzhSXwfKvEAX.P0uTIcnWqbkg0GLkJjPhhI1fIIJw0jJWW中", "12345"));

        // 2. 真实站点挂接 WordPressLoginPlugin：登录错密计失败、正密原地升级为 Identity V3、卸载插件后仍可登录
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(WordPressLoginPlugin)], cancellationToken: Ct);

        var accounts = new (string UserName, string Hash, string Password)[]
        {
            ("wp-p-short", PhpassShortHash, "12345"),
            ("wp-p-cjk", PhpassCjkHash, "密码测试"),
            ("wp-p-spaces", PhpassSpacesHash, " 1234 "),
            ("wp-b10-short", Wp10ShortHash, "12345"),
            ("wp-b10-spaces", Wp10SpacesHash, " 1234 "),
            ("wp-b12-cjk", Wp12CjkHash, "测试密码12"),
            ("wp-b10-long", Wp10LongHash, longPassword),
        };

        var userIds = new Dictionary<string, long>(StringComparer.Ordinal);
        var stampsBefore = new Dictionary<string, string?>(StringComparer.Ordinal);
        await using (var seedScope = site.CreateScope())
        {
            var users = seedScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = seedScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            foreach (var (userName, hash, _) in accounts)
            {
                var saved = await users.SaveAsync(new UserDraft
                {
                    UserName = userName,
                    Email = $"{userName}@example.com",
                    DisplayName = userName,
                    Roles = [CoreRoles.Subscriber],
                }, "placeholder-pass-1", Ct);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                var id = saved.User!.Id;
                userIds[userName] = id;

                await db.Users.Where(u => u.Id == id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(static u => u.PasswordHash, hash)
                        .SetProperty(static u => u.AccessFailedCount, 0), Ct);
                stampsBefore[userName] = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(static u => u.SecurityStamp).SingleAsync(Ct);
            }
        }

        await using (var loginScope = site.CreateScope())
        {
            var users = loginScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var db = loginScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var coreHasher = new PasswordHasher<UserRecord>();

            foreach (var (userName, legacyHash, plain) in accounts)
            {
                var id = userIds[userName];
                Assert.Null(await users.CheckPasswordAsync(userName, plain + "!", Ct));
                var afterWrong = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Ct);
                Assert.Equal(1, afterWrong.AccessFailedCount);
                Assert.Equal(legacyHash, afterWrong.PasswordHash);

                Assert.NotNull(await users.CheckPasswordAsync(userName, plain, Ct));
                var upgraded = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Ct);
                Assert.Equal(0, upgraded.AccessFailedCount);
                Assert.Equal(stampsBefore[userName], upgraded.SecurityStamp);
                Assert.NotNull(upgraded.PasswordHash);
                var decoded = Convert.FromBase64String(upgraded.PasswordHash);
                Assert.Equal(0x01, decoded[0]);
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(decoded.AsSpan(1, 4)));
                Assert.Equal(PasswordVerificationResult.Success, coreHasher.VerifyHashedPassword(new UserRecord(), upgraded.PasswordHash, plain));
            }
        }

        // 模拟插件停用卸载（无外部密码校验注册表）：已升级账户仍可通过核心 Identity V3 登录
        await using (var uninstalledScope = site.CreateScope())
        {
            var db = uninstalledScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var manager = uninstalledScope.ServiceProvider.GetRequiredService<UserManager<UserRecord>>();
            var roles = uninstalledScope.ServiceProvider.GetRequiredService<IRoleDirectory>();
            var slugs = uninstalledScope.ServiceProvider.GetRequiredService<ISlugGenerator>();
            var hooks = uninstalledScope.ServiceProvider.GetRequiredService<IHooks>();
            var standaloneUsers = new UserDirectory(db, manager, roles, slugs, hooks, factory.Fixture.Clock, NullLogger<UserDirectory>.Instance, passwordVerifiers: null);

            foreach (var (userName, _, plain) in accounts)
            {
                Assert.NotNull(await standaloneUsers.CheckPasswordAsync(userName, plain, Ct));
            }
        }
    }
}
