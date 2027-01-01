using JustSchwab.Services;
using Microsoft.Extensions.Logging;

namespace JustSchwab.Migrations;

/// <summary>持有账本锁后、加载设置前按顺序执行迁移。配置故障不阻止打开账本。</summary>
internal static class MigrationRunner
{
    public static string? Run(string folder, ILogger logger)
    {
        try
        {
            if (LegacySettingsMigration.Run(folder))
            {
                logger.LogInformation("旧配置迁移完成");
            }

            return null;
        }
        catch (Exception e)
        {
            logger.LogFailure("旧配置迁移失败", e);
            return $"无法迁移旧设置。请检查账本目录并重启，当前暂停自动备份和设置保存。\n{e.Message}";
        }
    }
}
