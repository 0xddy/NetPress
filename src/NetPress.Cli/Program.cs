using System.CommandLine;

var root = new RootCommand("NetPress 命令行工具（对应 WP-CLI，核心自带）");

root.Subcommands.Add(Pending("install", "初始化站点：建库、建管理员、写站点描述"));
root.Subcommands.Add(Pending("migrate", "执行核心与插件的待执行迁移"));

var user = new Command("user", "用户管理");
user.Subcommands.Add(Pending("create", "创建用户"));
root.Subcommands.Add(user);

var content = new Command("content", "内容管理");
content.Subcommands.Add(Pending("create", "创建内容"));
root.Subcommands.Add(content);

var plugin = new Command("plugin", "插件管理");
plugin.Subcommands.Add(Pending("list", "列出已安装插件"));
plugin.Subcommands.Add(Pending("enable", "启用插件（重建 Shell，不重启进程）"));
plugin.Subcommands.Add(Pending("disable", "停用插件（重建 Shell，不重启进程）"));
root.Subcommands.Add(plugin);

return root.Parse(args).Invoke();

static Command Pending(string name, string description)
{
    var command = new Command(name, $"{description}。阶段 2 实现。");
    command.SetAction(_ =>
    {
        Console.Error.WriteLine($"netpress {name}：尚未实现，见 docs/plan/30-roadmap.html 阶段 2。");
        return 2;
    });
    return command;
}
