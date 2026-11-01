# Forms 联系表单示例

这是阶段 8 的最小表单示例，仅依赖现有 NetPress SDK：字段校验 → 插件文档存储 → 管理员邮件通知。没有新后台或编辑器界面，也不提供公开读取提交内容的接口。

在仓库根目录打包：

```powershell
dotnet pack samples/Forms/NetPress.Samples.Forms.csproj -c Release -o artifacts/packages
```

通过后台「插件 → 安装插件」上传生成的 `netpress.samples.forms.*.nupkg` 并启用。使用本地宿主默认端口时，公开示例地址为 <http://localhost:5080/api/netpress.samples.forms/v1/contact>。GET 会生成防伪 cookie 和隐藏字段，并禁止缓存；匿名 POST 同样必须带有效令牌和 cookie。

字段都是必填：`name` 最多 100 字符，`email` 最多 254 字符且必须为不含 CR/LF 的单一邮箱地址，`message` 最多 4000 字符。POST 只收表单编码；防伪失败返回 403，字段非法返回 400，两种情况都不保存或通知。

主题模板可使用已注册的表单名；`form` 标签会输出 POST 地址及防伪隐藏字段：

```liquid
{% form 'sample-contact' %}
  <label>姓名 <input name="name" required maxlength="100" autocomplete="name"></label>
  <label>邮箱 <input name="email" type="email" required maxlength="254" autocomplete="email"></label>
  <label>留言 <textarea name="message" required maxlength="4000"></textarea></label>
  <button type="submit">提交</button>
{% endform %}
```

验证通过后先保存到本插件的 `submissions` 集合（GUID 键、UTC 提交时间、`email` 索引），然后读取「设置 → 常规」的管理员电子邮箱 `GeneralSettings.AdminEmail` 作为固定收件人。提交者邮箱只用作 Reply-To；客户端不能指定收件人。通知为纯文本，邮件种类为 `sample-contact`。

成功统一返回 HTTP 202，例如 `{"id":"…","notificationQueued":true}`。`notificationQueued` 只表示进入任务队列，并不保证投递完成。未配置管理员邮箱、未配置邮件传输或邮件钩子跳过发送时，文档仍保存成功并返回 `notificationQueued:false`。文档保存与邮件排队不是一个原子事务；通知异常可能出现在保存之后，重试提交会产生新的记录。

上线前需要配置管理员收件邮箱和邮件传输（`Mail:Host` 等 SMTP 配置；开发可用 `Mail:PickupDirectory`），并按站点需要补充入口限流、反垃圾、数据留存和个人信息访问控制。本示例演示 SDK 能力，不宣称生产就绪。默认示例页直接显示 JSON 回执，主题可自行提供提交后的交互。
