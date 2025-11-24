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
using SPTarkov.Server.Core.Models.Logging;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Repeatable;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services;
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
    public class Patchs(DatabaseService databaseService, ProfileHelper profileHelper, ModHelper modHelper, ISptLogger<Patchs> logger) : IOnLoad
    {
        public Task OnLoad()
        {
            new CompleteQuestPatch().Enable();
            new RemoveIntelligenceCenterPatch().Enable();
            new PmcProfilePatch(databaseService, profileHelper, modHelper, logger).Enable();
            new TraderRepairPatch(databaseService, profileHelper, modHelper, logger).Enable();
            new RepairWithKitPatch(databaseService, profileHelper, modHelper, logger).Enable();
            return Task.CompletedTask;
        }
    }


    #region 完成重复任务后即时生成新任务
    /// <summary>
    /// 完成重复任务后即时生成新任务
    /// </summary>
    public class CompleteQuestPatch : AbstractPatch
    {
        private static RepeatableQuest? _completedQuest;
        private static string? _questType;

        protected override MethodBase GetTargetMethod()
        {
            return typeof(QuestController).GetMethod(nameof(QuestController.CompleteQuest));
        }

        [PatchPrefix]
        public static void PatchPrefix(PmcData pmcData, CompleteQuestRequestData request, MongoId sessionId)
        {
            foreach (var quest in pmcData.RepeatableQuests)
            {
                var currentCompletedQuest = quest.ActiveQuests.FirstOrDefault(q => q.Id == request.QuestId);
                if (currentCompletedQuest is not null)
                {
                    _completedQuest = quest.ActiveQuests.FirstOrDefault(q => q.Id == request.QuestId);
                    _questType = quest.Name;
                    return;
                }
            }
        }

        [PatchPostfix]
        public static ItemEventRouterResponse Postfix(ItemEventRouterResponse __result, PmcData pmcData, CompleteQuestRequestData request, MongoId sessionId)
        {
            if (_completedQuest is null) return __result;

            var replaced = false;
            var newlyGeneratedQuests = new List<PmcDataRepeatableQuest>();
            var cloner = ServiceLocator.ServiceProvider.GetService<ICloner>();
            var logger = ServiceLocator.ServiceProvider.GetService<ISptLogger<QuestController>>();

            foreach (var quest in pmcData.RepeatableQuests)
            {
                if (_questType != quest.Name) continue;

                var typeToGenerate = quest.Name;
                var repeatableConfig = ServiceLocator.ServiceProvider.GetService<ConfigServer>().GetConfig<QuestConfig>().RepeatableQuests.FirstOrDefault(q => q.Name == typeToGenerate);
                Traverse traverseInstance = Traverse.Create(ServiceLocator.ServiceProvider.GetService<RepeatableQuestController>());
                var questPool = traverseInstance.Method("GenerateQuestPool", repeatableConfig, pmcData.Info.Level).GetValue<QuestTypePool>();
                var replacementRepeatable = traverseInstance.Method("AttemptToGenerateRepeatableQuest", sessionId, pmcData, questPool, repeatableConfig).GetValue<RepeatableQuest?>();

                if (replacementRepeatable is not null)
                {
                    replacementRepeatable.Side = repeatableConfig.Side.ToString();
                    quest.ActiveQuests.Add(replacementRepeatable);

                    var newRequirements = new ChangeRequirement();
                    newRequirements.ChangeCost = replacementRepeatable.ChangeCost;
                    newRequirements.ChangeStandingCost = replacementRepeatable.ChangeStandingCost;

                    quest.ChangeRequirement[replacementRepeatable.Id] = newRequirements;

                    replaced = true;
                }

                newlyGeneratedQuests.Add(cloner.Clone(quest));

                if (replaced)
                {
                    __result.ProfileChanges[sessionId].RepeatableQuests = newlyGeneratedQuests;
                    _completedQuest = null;
                    return __result;
                }
            }

            return __result;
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
            return typeof(RepeatableQuestController).GetMethod("PlayerHasDailyScavQuestsUnlocked",
                BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [PatchPrefix]
        public static bool Prefix(ref bool __result)
        {
            __result = true;

            return false;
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
        private static ModHelper _modHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig modConfig = new();

        public PmcProfilePatch(DatabaseService databaseService, ProfileHelper profileHelper, ModHelper modHelper, ISptLogger<Patchs> logger) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _modHelper = modHelper;
            _logger = logger;
            var pathToMod = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());  //获取程序集所在路径
            modConfig = _modHelper.GetJsonDataFromFile<ModConfig>(System.IO.Path.Join(pathToMod, "config"), "config.json"); //获取config.json中的配置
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
                if (!modConfig.Health_Enable) return;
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
                _logger.LogWithColor($"PMC{PmcProfile.ProfileInfo.Username}-{sessionId} 血量修改成功，当前身体血量倍数为{modConfig.Health_Body_Multiplier} / 四肢血量倍数为{modConfig.Health_Limbs_Multiplier}", LogTextColor.Red);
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
        private static ModHelper _modHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig modConfig = new();

        public TraderRepairPatch(DatabaseService databaseService, ProfileHelper profileHelper, ModHelper modHelper, ISptLogger<Patchs> logger) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _modHelper = modHelper;
            _logger = logger;
            var pathToMod = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());  //获取程序集所在路径
            modConfig = _modHelper.GetJsonDataFromFile<ModConfig>(System.IO.Path.Join(pathToMod, "config"), "config.json"); //获取config.json中的配置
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
            if (!modConfig.Repair_Enable) return;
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
        private static ModHelper _modHelper;
        private static ISptLogger<Patchs> _logger;
        private static ModConfig modConfig = new();

        public RepairWithKitPatch(DatabaseService databaseService, ProfileHelper profileHelper, ModHelper modHelper, ISptLogger<Patchs> logger) : base()
        {
            _databaseService = databaseService;
            _profileHelper = profileHelper;
            _modHelper = modHelper;
            _logger = logger;
            var pathToMod = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());  //获取程序集所在路径
            modConfig = _modHelper.GetJsonDataFromFile<ModConfig>(System.IO.Path.Join(pathToMod, "config"), "config.json"); //获取config.json中的配置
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
            if (!modConfig.Repair_Enable) return;                       //是否启用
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




