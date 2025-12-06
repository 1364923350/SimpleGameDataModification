using HarmonyLib;
using HarmonyLib.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Eft.Repair;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Logging;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Repeatable;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace SimpleGameDataModification
{
    [Injectable(TypePriority = OnLoadOrder.PreSptModLoader)]
    public class Patchs(RepeatableQuestController repeatableQuestController, TimeUtil timeUtil, DatabaseService databaseService, ProfileHelper profileHelper, ModHelper modHelper, ISptLogger<Patchs> logger) : IOnLoad
    {
        public Task OnLoad()
        {
            var pathToMod = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());  //获取程序集所在路径
            var modConfig = modHelper.GetJsonDataFromFile<ModConfig>(System.IO.Path.Join(pathToMod, "config"), "config.json"); //获取config.json中的配置
            new BackupLocalTimePatch().Enable();
            new SilenceScavQuestRemoveLogPatch().Enable();
            new RemoveIntelligenceCenterPatch().Enable();
            new RefreshRepeatableOnCompleteQuestPatch(repeatableQuestController, logger, modConfig, timeUtil).Enable();
            new PmcProfilePatch(databaseService, profileHelper, logger, modConfig).Enable();
            new TraderRepairPatch(databaseService, profileHelper, logger, modConfig).Enable();
            new RepairWithKitPatch(databaseService, profileHelper, logger, modConfig).Enable();
            return Task.CompletedTask;
        }
    }

    #region 备份文件名使用本地时间（北京时间）而不是 UTC
    public class BackupLocalTimePatch : AbstractPatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(BackupService).GetMethod("GenerateBackupDate", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        [PatchPrefix]
        public static bool Prefix(ref string __result)
        {
            __result = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            return false; //阻止原方法运行
        }
    }
    #endregion

    #region 去除"无法从存档中移除scav任务"的日志
    /// <summary>
    /// 去除"无法从存档：{}中移除scav任务：{}"的日志
    /// </summary>
    public class SilenceScavQuestRemoveLogPatch : AbstractPatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(QuestHelper).GetMethod("RemoveQuestFromScavProfile", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        }

        [PatchPrefix]
        public static bool Prefix()
        {
            //不做任何处理，直接跳过原方法
            return false;
        }
    }
    #endregion

    #region 移除每日Scav任务需要情报中心解锁限制
    /// <summary>
    /// 移除每日Scav任务需要情报中心解锁限制
    /// </summary>
    public class RemoveIntelligenceCenterPatch : AbstractPatch
    {

        protected override MethodBase GetTargetMethod()
        {
            return typeof(RepeatableQuestController).GetMethod("PlayerHasDailyScavQuestsUnlocked", BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [PatchPrefix]
        public static bool Prefix(ref bool __result)
        {
            __result = true;
            return false;
        }
    }
    #endregion

    #region 完成所有每日/每周/Scav可重复任务后生成新的每日/每周/Scav可重复任务
    /// <summary>
    /// 完成所有每日/每周/Scav可重复任务后生成新的每日/每周/Scav可重复任务
    /// </summary>
    public class RefreshRepeatableOnCompleteQuestPatch : AbstractPatch
    {
        private static RepeatableQuestController _repeatableController;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig _modConfig;
        private static TimeUtil _timeUtil;

        public RefreshRepeatableOnCompleteQuestPatch(
            RepeatableQuestController repeatableQuestController,
            ISptLogger<Patchs> logger,
            ModConfig modConfig,
            TimeUtil timeUtil) : base()
        {
            _repeatableController = repeatableQuestController;
            _modConfig = modConfig;
            _logger = logger;
            _timeUtil = timeUtil;
        }

        protected override MethodBase GetTargetMethod()
        {
            return typeof(QuestController).GetMethod(nameof(QuestController.CompleteQuest));
        }


        [PatchPostfix]
        public static void Postfix(PmcData pmcData, CompleteQuestRequestData request, MongoId sessionId, ref ItemEventRouterResponse __result)
        {
            if (!_modConfig.RefreshRepeatableWhenAllSuccess_Enable) return;
            var now = _timeUtil.GetTimeStamp();
            if (!__result.ProfileChanges.TryGetValue(sessionId, out var profileChange)) return;

            //找到本次完成的任务属于的哪一组（Daily/Weekly/Daily_Savage）可重复任务
            var container = pmcData.RepeatableQuests?.FirstOrDefault(c => c.ActiveQuests?.Any(q => q.Id == request.QuestId) == true);
            if (container == null || container.EndTime <= now) return;// 没找到（可能不是可重复任务） 或 本组任务已到期 → 什么都不做

            //这组ActiveQuests任务对应的Quests里的任务状态是否都为完成，在Quests找不到对应任务证明未接取
            bool allDone = container.ActiveQuests!.All(activeQuest => pmcData.Quests.Any(quest => quest.QId == activeQuest.Id && quest.Status == QuestStatusEnum.Success));
            if (!allDone) return; //有未接任务或未完成任务，不刷新

            container.EndTime = now;              //更新结束时间为当前时间
            var newQuestList = _repeatableController.GetClientRepeatableQuests(sessionId);  //获取新任务
            profileChange.RepeatableQuests = newQuestList;
            _logger.LogWithColor($"{container.Name}任务已刷新", LogTextColor.Red);
            //return;
        }
    }
    #endregion

    #region 游戏开始时修改PMC存档血量
    /// <summary>
    /// 游戏开始时修改PMC存档血量
    /// </summary>
    public class PmcProfilePatch : AbstractPatch
    {
        private static DatabaseService _databaseService;
        private static ProfileHelper _profileHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModHelper _modHelper;
        private static ModConfig _modConfig;

        public PmcProfilePatch(DatabaseService databaseService, ProfileHelper profileHelper, ISptLogger<Patchs> logger, ModConfig modConfig) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _logger = logger;
            _modConfig = modConfig;
        }

        protected override MethodBase? GetTargetMethod()
        {
            return typeof(GameController).GetMethod(nameof(GameController.GameStart));
        }

        [PatchPrefix]
        public static void PatchPrefix(string url, MongoId sessionId, long startTimeStampMs)
        {
            return;
        }


        [PatchPostfix]
        public static void Postfix(string url, MongoId sessionId, long startTimeStampMs)
        {
            try
            {
                if (!_modConfig.Health_Enable) return;
                var ProfilesConfig = _databaseService.GetTables().Templates.Profiles;   //PMC不同版本的预设参数
                var PmcProfile = _profileHelper.GetFullProfile(sessionId);              //根据ID获取PMC存档
                var pmcData = PmcProfile.CharacterData!.PmcData;
                if (pmcData == null || pmcData.Health == null) return;
                var ProfileSide = ProfilesConfig[PmcProfile.ProfileInfo!.Edition!];       //根据存档版本获取对应版本预设
                var templateSide = pmcData.Info!.Side switch { "Bear" => ProfileSide.Bear, "Usec" => ProfileSide.Usec, _ => null };  //根据阵营获取对应阵营预设
                if (templateSide == null) return;
                foreach (var part in pmcData.Health!.BodyParts!)
                {
                    part.Value!.Health!.Maximum = templateSide.Character!.Health!.BodyParts![part.Key].Health!.Maximum;    //修改PMC存档血量为预设血量
                }
                _logger.LogWithColor($"PMC{PmcProfile.ProfileInfo.Username}-{sessionId} 血量修改成功，当前身体血量倍数为{_modConfig.Health_Body_Multiplier} / 四肢血量倍数为{_modConfig.Health_Limbs_Multiplier}", LogTextColor.Red);
                return;
            }
            catch (Exception ex)
            {
                _logger.Error("修改存档时报错 ", ex);
                throw;
            }
        }

    }
    #endregion

    #region 商人处修理物品时修复最大耐久
    /// <summary>
    /// 商人处修理物品时修复最大耐久
    /// </summary>
    public class TraderRepairPatch : AbstractPatch
    {

        private static DatabaseService _databaseService;
        private static ProfileHelper _profileHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig _modConfig;

        public TraderRepairPatch(DatabaseService databaseService, ProfileHelper profileHelper, ISptLogger<Patchs> logger, ModConfig modConfig) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _logger = logger;
            _modConfig = modConfig;
        }

        protected override MethodBase? GetTargetMethod()
        {
            return typeof(RepairController).GetMethod(nameof(RepairController.TraderRepair));
        }

        [PatchPrefix]
        public static void PatchPrefix(MongoId sessionID, TraderRepairActionDataRequest request, PmcData pmcData)
        {
            return;
        }


        [PatchPostfix]
        public static void Postfix(MongoId sessionID, TraderRepairActionDataRequest request, PmcData pmcData, ref object __result)
        {
            if (!_modConfig.Repair_Enable) return;
            // __result 是 TraderRepair 返回的 ItemEventRouterResponse
            if (__result is not ItemEventRouterResponse output) return;
            if (!output.ProfileChanges.TryGetValue(sessionID, out ProfileChange? profileChange)) return;

            var changedItems = profileChange.Items!.ChangedItems;
            foreach (var item in changedItems!)
            {

                if (_databaseService.GetTables().Templates.Items.TryGetValue(item.Template, out var itemTemplate))  //获取待修理物品的最大耐久值
                {
                    if (item.Upd?.Repairable == null) continue;
                    if (item.Upd.Repairable.MaxDurability != itemTemplate.Properties!.MaxDurability)
                    {
                        // 修复最大耐久
                        item.Upd.Repairable.MaxDurability = itemTemplate.Properties.MaxDurability;
                        //_logger.LogWithColor($"修理最大耐久成功", LogTextColor.Red);
                    }
                }
            }
        }
    }
    #endregion

    #region 维修套件修理物品时修复最大耐久
    /// <summary>
    /// 维修套件修理物品时修复最大耐久
    /// </summary>
    public class RepairWithKitPatch : AbstractPatch
    {
        private static DatabaseService _databaseService;
        private static ProfileHelper _profileHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig _modConfig;

        public RepairWithKitPatch(DatabaseService databaseService, ProfileHelper profileHelper, ISptLogger<Patchs> logger, ModConfig modConfig) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _logger = logger;
            _modConfig = modConfig;
        }
        protected override MethodBase? GetTargetMethod()
        {
            return typeof(RepairController).GetMethod(nameof(RepairController.RepairWithKit));
        }

        [PatchPrefix]
        public static void PatchPrefix(MongoId sessionId, RepairActionDataRequest body, PmcData pmcData)
        {
            return;
        }

        [PatchPostfix]
        public static void Postfix(MongoId sessionId, RepairActionDataRequest body, PmcData pmcData, ref object __result)
        {
            if (!_modConfig.Repair_Enable) return;                       //是否启用
            if (__result is not ItemEventRouterResponse output) return; //拿到原函数的返回值
            if (!output.ProfileChanges.ContainsKey(sessionId)) return;  //判断是否包含该玩家的存档的更改

            var changedItems = output.ProfileChanges[sessionId].Items!.ChangedItems;

            foreach (var item in changedItems!)
            {
                if (_databaseService.GetTables().Templates.Items.TryGetValue(item.Template, out var itemTemplate))  //获取待修理物品的最大耐久值
                {
                    if (item.Upd?.Repairable == null) continue;                                     //避免遇到被修改的钱，钱没有耐久
                    if (item.Upd.Repairable.MaxDurability != itemTemplate.Properties!.MaxDurability)
                    {
                        item.Upd.Repairable.MaxDurability = itemTemplate.Properties.MaxDurability;  //修复最大耐久
                        //_logger.LogWithColor($"修理最大耐久成功", LogTextColor.Red);
                    }
                }
            }
        }

    }
    #endregion
}




