using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Enums.Hideout;
using SPTarkov.Server.Core.Models.Logging;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Xml;


namespace SimpleGameDataModification
{
    [Injectable(InjectionType.Singleton, null, TypePriority = OnLoadOrder.PostDBModLoader + 20)]

    public class SimpleGameDataModification(
            ISptLogger<SimpleGameDataModification> logger,
            DatabaseService databaseService,
            ConfigServer configServer,
            //SaveServer saveServer,
            ModHelper modHelper
            ) : IOnLoad
    {
        /*备用
         * 官方Mod示例：https://github.com/sp-tarkov/server-mod-examples
         * 生成MongoID：https://observablehq.com/@hugodf/mongodb-objectid-generator 使Mod无需MongoID的Mod https://sns.oddba.cn/151021.html
         * 
         */

        private ModConfig modConfig = new();

        public Task OnLoad()
        {
            var pathToMod = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());  //获取程序集所在路径
            modConfig = modHelper.GetJsonDataFromFile<ModConfig>(System.IO.Path.Join(pathToMod, "config"), "config.json");  //获取config.json中的配置
            //logger.LogWithColor($"config :\r\n Health_Multiplier-{modConfig.Health_Multiplier}", LogTextColor.Green);


#if false
            if (!Debugger.IsAttached)
            {
                Debugger.Launch();  //调试
            }
#endif


            EditPmcDefaultHealth();
            EditItems();
            EditConfig();
            EditLocations();
            EditHideout();

            return Task.CompletedTask;
        }



        #region EditPmcDefaultHealth 修改不同版本PMC的预设血量
        /// <summary>
        /// 修改不同版本PMC的预设血量
        /// </summary>
        private void EditPmcDefaultHealth()
        {
            if (!modConfig.Health_Enable) return;
            var Profiles = databaseService.GetTables().Templates.Profiles;                  //PMC不同版本的预设参数
            foreach (var profile in Profiles)
            {
                foreach (var sideData in new[] { profile.Value.Bear, profile.Value.Usec })  //同版本下的不同阵营
                {
                    var BodyParts = sideData!.Character!.Health!.BodyParts;                 //身体部位列表
                    foreach (var part in BodyParts!)
                    {
                        var health_multiplier = (part.Key is "Head" or "Chest" or "Stomach") ? modConfig.Health_Body_Multiplier : modConfig.Health_Limbs_Multiplier;
                        part.Value.Health!.Current *= health_multiplier;    //修改当前血量*config里的倍数
                        part.Value.Health.Maximum *= health_multiplier;     //修改最大血量*倍数
                    }
                }
            }
        }
        #endregion


        #region EditLocations 地图设置修改
        /// <summary>
        /// 地图设置修改
        /// </summary>
        private void EditLocations()
        {
            if (!modConfig.Locations_Enable) return;
            logger.LogWithColor("已启用  地图参数修改", LogTextColor.Yellow);

            #region 地图战利品倍率
            var locationConfig = configServer.GetConfig<LocationConfig>();
            //动态战利品（地面随机刷新的物品）倍率 容器外
            locationConfig.LooseLootMultiplier.ToList().ForEach(x => { locationConfig.LooseLootMultiplier[x.Key] *= modConfig.Locations_LooseLoot_Multiplier; });
            //静态战利品（固定容器内的物品）倍率 容器内
            locationConfig.StaticLootMultiplier.ToList().ForEach(x => { locationConfig.StaticLootMultiplier[x.Key] *= modConfig.Locations_StaticLoot_Multiplier; });
            #endregion

            var locations = databaseService.GetTables().Locations;
            //海关，工厂白天，工厂晚上，立交桥，实验室，迷宫，灯塔，储备站，中心区，中心区高等级，海岸线，塔科夫街区，森林
            var _locations = new[] { locations.Bigmap, locations.Factory4Day, locations.Factory4Night, locations.Interchange, locations.Laboratory, locations.Labyrinth, locations.Lighthouse, locations.RezervBase, locations.Sandbox, locations.SandboxHigh, locations.Shoreline, locations.TarkovStreets, locations.Woods };

            foreach (var location in _locations)
            {

                //获取所有PMC撤离点所需要的出生点（比如在左边出生，就需要跑到右边撤离）
                var entryPoints = string.Join(",", location.AllExtracts.ToList()
                    .Where(x => x.Side == "Pmc" && !string.IsNullOrEmpty(x.EntryPoints))
                    .SelectMany(x => x.EntryPoints!.Split(",", StringSplitOptions.RemoveEmptyEntries))
                    .Select(x => x.Trim()).Distinct());

                #region 修改撤离点条件
                foreach (var exit in location.AllExtracts)
                {
                    exit.Chance = 100;                                          //修改撤离点撤离概率 （如码头的船）
                    exit.ChancePVE = 100;
                    exit.ExfiltrationTime = exit.ExfiltrationTime >= 15 ? Math.Round((exit.ExfiltrationTime ?? 0) * 0.2) : exit.ExfiltrationTime;             //修改过长的撤离所需时间为1/5
                    exit.ExfiltrationTimePVE = exit.ExfiltrationTimePVE >= 15 ? Math.Round((exit.ExfiltrationTimePVE ?? 0) * 0.2) : exit.ExfiltrationTimePVE;
                    if (exit.PassageRequirement == RequirementState.ScavCooperation || exit.PassageRequirement == RequirementState.Reference || exit.PassageRequirement == RequirementState.Empty)  //合作撤离 || 攀爬点（冰镐+绳索）|| 不能背包
                    {
                        exit.PassageRequirement = RequirementState.None;        //无条件
                        exit.ExfiltrationType = ExfiltrationType.Individual;
                        if (exit.PassageRequirement == RequirementState.Empty) exit.RequiredSlot = EquipmentSlots.FirstPrimaryWeapon;
                    }
                    if (exit.Side == "Pmc") exit.EntryPoints = entryPoints;     //PMC撤离点全出生点可用
                    if (exit.Side == "Scav")
                    {
                        exit.EntryPoints = entryPoints;                         //Scav撤离点 PMC全出生点可用
                        exit.Side = "Coop";                                     //Scav撤离点改为合作撤离即PMC可用
                    }
                }
                #endregion

                #region 地图设置
                var _base = location.Base;
                _base.EscapeTimeLimit *= modConfig.Locations_EscapeTimeLimit_Multiplier;    //战局时长 x 倍数
                _base.ExitCount += 6;                                           //可用撤离点数量
                foreach (var exit in _base.Exits)                               //地图撤离点
                {
                    exit.EntryPoints = entryPoints;                             //撤离点 全出生点可用
                    exit.Chance = 100;                                          //修改撤离点撤离概率 （如码头的船）
                    exit.ChancePVE = 100;
                    exit.ExfiltrationTime = exit.ExfiltrationTime >= 15 ? Math.Round((exit.ExfiltrationTime ?? 0) * 0.2) : exit.ExfiltrationTime;             //修改过长的撤离所需时间为1/5
                    exit.ExfiltrationTimePVE = exit.ExfiltrationTimePVE >= 15 ? Math.Round((exit.ExfiltrationTimePVE ?? 0) * 0.2) : exit.ExfiltrationTimePVE;
                    if (exit.PassageRequirement == RequirementState.ScavCooperation || exit.PassageRequirement == RequirementState.Reference || exit.PassageRequirement == RequirementState.Empty)  //合作撤离 || 攀爬点（冰镐+绳索）|| 不能背包
                    {
                        exit.PassageRequirement = RequirementState.None;        //撤离无条件
                        exit.ExfiltrationType = ExfiltrationType.Individual;    //个人撤离
                        if (exit.PassageRequirement == RequirementState.Empty) exit.RequiredSlot = EquipmentSlots.FirstPrimaryWeapon;   //去掉无背包才能撤离的条件
                    }
                }

                foreach (var boss in _base.BossLocationSpawn)   //100%刷新Boss
                {
                    if (boss.BossName == "bossPartisan" ||      //Partisan    海关/森林/海岸线/灯塔 老登/绊雷
                        boss.BossName == "sectantPriest" ||     //邪教徒      工厂/中心区/海关/森林/海岸线
                        boss.BossName == "bossKnight" ||        //三狗        海关/森林/海岸线/灯塔 骑士/大胡子/鹰眼
                        boss.BossName == "bossKolontay" ||      //Kollontay   中心区/塔科夫街区 葛朗台
                        boss.BossName == "bossSanitar" ||       //Sanitar     海岸线
                        boss.BossName == "bossTagilla" ||       //Tagilla     工厂 锤哥
                        boss.BossName == "bossKilla" ||         //Killa       立交桥 K酱
                        boss.BossName == "bossGluhar" ||        //Glukhar     储备站 格鲁哈
                        boss.BossName == "bossBully" ||         //Reshala     海关
                        boss.BossName == "bossKojaniy" ||       //Shturman    森林 谢三枪
                        boss.BossName == "bossBoar" ||          //Kaban       街区 卡班
                        boss.BossName == "bossZryachiy" ||      //Zryachiy    灯塔 小鹿
                        boss.BossName == "bossTagillaAgro" ||   //Shadow of Tagilla 迷宫 免疫爆炸物伤害和绊雷
                        boss.BossName == "bossKillaAgro"        //Vengeful Killa    迷宫
                                                                //boss.BossName == "pmcBot" ||            //Raider美军 储备站/实验室
                                                                //boss.BossName == "exUsec" ||            //Rogue 灯塔 游荡者
                                                                //boss.BossName == "gifter" ||            //圣诞老人
                                                                //boss.BossName == "arenaFighterEvent" || //寻血猎犬
                        )
                    {
                        boss.BossChance = 100;
                    }

                }

                foreach (var airdrop in _base.AirdropParameters ?? [])    //空投
                {
                    //airdrop.AirdropPointDeactivateDistance = 50;
                    airdrop.MinimumPlayersCountToSpawnAirdrop = 1;  //6 生成空投所需的最少玩家数量
                    airdrop.PlaneAirdropChance = 1;                 //0.2 空投概率
                    //airdrop.PlaneAirdropCooldownMax = 300;          //空投最大冷却时间
                    //airdrop.PlaneAirdropCooldownMin = 100;          //最小
                    //airdrop.PlaneAirdropEnd = 1800;                 //空投结束时间
                    //airdrop.PlaneAirdropMax = 1;                    //空投最大数量
                    airdrop.PlaneAirdropStartMax = 30;              //900 空投开始时间上限
                    airdrop.PlaneAirdropStartMin = 10;              //300 下限
                    //airdrop.UnsuccessfulTryPenalty = 600;           //尝试失败惩罚
                }

                #endregion
            }

        }
        #endregion


        #region EditItems 修改物品属性
        /// <summary>
        /// 物品属性修改
        /// </summary>
        private void EditItems()
        {
            if (!modConfig.Items_Enable) return;
            logger.LogWithColor("已启用  物品属性修改", LogTextColor.Yellow);
            databaseService.GetTables().Locales.Global.TryGetValue("ch", out var chinese);
            //var chinese2 = localeService.GetLocaleDb("ch");
            var Items = databaseService.GetTables().Templates.Items;
            foreach (var item in Items)
            {
                var idList = new HashSet<MongoId>();
                var itemId = item.Key;
                var itemData = item.Value;
                var itemProperties = itemData.Properties;


                #region 物品全检视 可在市场出售购买
                if (itemData.Type == "Item")
                {
                    itemProperties!.ExaminedByDefault = true;          //物品全检视
                    itemProperties.CanSellOnRagfair = true;            //可在跳蚤市场出售
                    itemProperties.CanRequireOnRagfair = true;         //可在跳蚤市场购买
                    itemProperties.RaidModdable = itemProperties.RaidModdable != null ? true : null;                //战局中是否可以改装
                }
                #endregion

                #region 修改角色装备和物品栏属性（主武器/枪套/刀鞘等）
                if (false && itemId == "55d7217a4bdc2d86028b456d")
                {
                    var filters = itemProperties.Slots
                        .Where(o => o.Name == "FirstPrimaryWeapon")
                        .SelectMany(o => o.Properties!.Filters!.FirstOrDefault()!.Filter ?? []);

                    itemProperties.Slots.ToList()[2].Properties.Filters.ToList()[0].Filter.UnionWith(filters);  //Holster 枪套可装主武器栏的东西
                    itemProperties.Slots.ToList()[3].Properties.Filters.ToList()[0].Filter.UnionWith(filters);  //Scabbard 刀鞘
                    //依次是FirstPrimaryWeapon、SecondPrimaryWeapon、Holster、Scabbard、FaceCover、Headwear、TacticalVest、SecuredContainer、Backpack、ArmorVest、Pockets、Earpiece、Dogtag、Eyewear、ArmBand
                }
                #endregion

                #region 物品容量大小
                if (itemProperties?.Grids != null)
                {
                    var itemGrids = itemProperties?.Grids.ToList();

                    #region 口袋大小
                    //pmc普通 || pmc蓝边 || scav
                    if (itemData.Parent == "557596e64bdc2dc2118b4571" && (itemId == "627a4e6b255f7527fb05a0f6" || itemId == "65e080be269cbd5c5005e529" || itemId == "557ffd194bdc2d28148b457f"))
                    {
                        var grids = itemGrids!.Take(2).ToList(); //只修改前两个口袋，总宽度不建议超过4格
                        foreach (var grid in grids)
                        {
                            grid.Properties!.CellsH = 2;  //宽
                            grid.Properties!.CellsV = 2;  //宽
                        }
                        itemProperties!.Grids = grids;
                    }
                    #endregion

                    #region 所有安全箱
                    if (itemData.Parent == "5448bf274bdc2dfc2f8b456a")
                    {
                        itemProperties!.Weight = -500;   //负重
                        var cellsH = (int?)(itemGrids[0].Properties.CellsH * 2);
                        var cellsV = (int?)(itemGrids[0].Properties.CellsV * 3);
                        itemGrids![0].Properties!.CellsH = cellsH > 6 ? 6 : cellsH;
                        itemGrids![0].Properties!.CellsV = cellsV > 13 ? 13 : cellsV;
                        itemGrids![0].Properties!.Filters = [new() { Filter = [new("54009119af1c881c07000029")], ExcludedFilter = [] }];  //去除安全箱内物品存放限制
                    }
                    #endregion

                    #region 背包扩容
                    if (modConfig.Items_Backpack_Enable && itemData.Parent == "5448e53e4bdc2d60728b4567")
                    {
                        foreach (var grid in itemGrids!)
                        {
                            if (itemGrids.Count == 1)   //给只有一整格的背包扩容，多格的改了容易错位遮挡
                            {
                                grid.Properties!.CellsH = (int?)Math.Ceiling((grid.Properties.CellsH ?? 0.0) * 1.5 > 6 ? 6 : (grid.Properties.CellsH ?? 0.0) * 1.5);    //宽
                                grid.Properties.CellsV = (int?)Math.Ceiling((grid.Properties.CellsV ?? 0.0) * 1.5 > 10 ? 10 : (grid.Properties.CellsV ?? 0.0) * 1.5);   //高
                            }
                            grid.Properties!.Filters = [new() { Filter = [new("54009119af1c881c07000029")], ExcludedFilter = [] }];  //去除背包内物品存放限制
                        }
                    }
                    #endregion

                    #region 钱箱
                    if (itemId == "59fb016586f7746d0d4b423a")
                    {
                        itemGrids![0].Properties!.CellsH = 8;
                        itemGrids![0].Properties!.CellsV = 8;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("59fb016586f7746d0d4b423a"));  //可存放物品添加钱箱
                    }
                    #endregion

                    #region 物品箱
                    if (itemId == "59fb042886f7746c5005a7b2")
                    {
                        itemGrids![0].Properties!.CellsH = 10;
                        itemGrids![0].Properties!.CellsV = 10;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("59fb042886f7746c5005a7b2"));  //可存放物品添加物品箱
                    }
                    #endregion

                    #region 保温箱
                    if (itemId == "5c093db286f7740a1b2617e3")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("5c093db286f7740a1b2617e3"));  //可存放物品添加保温箱
                    }
                    #endregion

                    #region 医疗箱
                    if (itemId == "5aafbcd986f7745e590fff23")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("5aafbcd986f7745e590fff23"), new("619cbf7d23893217ec30b689")]);  //可存放物品添加医疗箱/注射器收纳盒
                    }
                    #endregion

                    #region 主播物品箱
                    if (itemId == "66bc98a01a47be227a5e956e")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("66bc98a01a47be227a5e956e"));  //可存放物品添加主播物品箱
                    }
                    #endregion

                    #region 手榴弹箱
                    if (itemId == "5e2af55f86f7746d4159f07c")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("5e2af55f86f7746d4159f07c"));  //可存放物品添加手榴弹箱
                    }
                    #endregion

                    #region 弹匣箱
                    if (itemId == "5c127c4486f7745625356c13")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("5c127c4486f7745625356c13"));  //可存放物品添加弹匣箱
                    }
                    #endregion

                    #region 弹药箱
                    if (itemId == "5aafbde786f774389d0cbc0f")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("5aafbde786f774389d0cbc0f"));  //可存放物品添加弹药箱
                    }
                    #endregion

                    #region 手枪收纳箱
                    if (itemId == "567143bf4bdc2d1a0f8b4567")
                    {
                        itemGrids![0].Properties!.CellsH = 20;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("567143bf4bdc2d1a0f8b4567"));  //可存放物品添加手枪收纳箱
                    }
                    #endregion

                    #region 狗牌包
                    if (itemId == "5c093e3486f77430cb02e593")
                    {
                        itemGrids![0].Properties!.CellsH = 14;
                        itemGrids![0].Properties!.CellsV = 14;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("5c093e3486f77430cb02e593"));  //可存放物品添加狗牌包
                    }
                    #endregion

                    #region 注射器收纳盒
                    if (itemId == "619cbf7d23893217ec30b689")
                    {
                        itemGrids![0].Properties!.CellsH = 8;
                        itemGrids![0].Properties!.CellsV = 8;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.Add(new("619cbf7d23893217ec30b689"));  //可存放物品添加注射器收纳盒
                    }
                    #endregion

                    #region 文件包 || 钥匙卡收纳盒
                    if (itemId == "590c60fc86f77412b13fddcf" || itemId == "619cbf9e0a7c3a1a2731940a")
                    {
                        itemGrids![0].Properties!.CellsH = 10;
                        itemGrids![0].Properties!.CellsV = 10;
                    }
                    #endregion

                    #region 钥匙收纳器 || Gingy钥匙串
                    if (itemId == "59fafd4b86f7745ca07e1232" || itemId == "62a09d3bcf4a99369e262447")
                    {
                        itemGrids![0].Properties!.CellsH = 10;
                        itemGrids![0].Properties!.CellsV = 10;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("59fafd4b86f7745ca07e1232"), new("62a09d3bcf4a99369e262447")]);  //可存放物品添加 钥匙收纳器/Gingy钥匙串 
                    }
                    #endregion

                    #region 钥匙箱
                    if (itemId == "67d3ed3271c17ff82e0a5b0b")
                    {
                        itemGrids![0].Properties!.CellsH = 11;
                        itemGrids![0].Properties!.CellsV = 7;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("67d3ed3271c17ff82e0a5b0b")]);  //可存放物品添加 钥匙箱 
                    }
                    #endregion

                    #region 小型S I C C包，额外可收纳物品
                    if (itemId == "5d235bb686f77443f4331278")
                    {
                        itemGrids![0].Properties!.CellsH = 8;
                        itemGrids![0].Properties!.CellsV = 8;
                        itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("5d235bb686f77443f4331278"), new("619cbf9e0a7c3a1a2731940a"), new("5448ecbe4bdc2d60728b4568"), new("567849dd4bdc2d150f8b456e")]);  //可存放物品添加 SICC 钥匙卡收纳盒 信息 地图 
                    }
                    #endregion

                    #region T H I C C物品箱 || T H I C C武器箱 || 武器箱 || 防弹插板箱
                    if (itemId == "5c0a840b86f7742ffa4f2482" || itemId == "5b6d9ce188a4501afc1b2b25" || itemId == "59fb023c86f7746d0d4b423c" || itemId == "67600929bd0a0549d70993f6")
                    {
                        // itemProps.Width = 5;     //占用格子的宽
                        // itemProps.Height = 3;    //占用格子的高
                        var cellsH = (int?)(itemGrids![0].Properties!.CellsH * 3);        //宽 默认14
                        var cellsV = (int?)(itemGrids[0].Properties!.CellsV * 1.4);      //高 默认14
                        itemGrids![0].Properties!.CellsH = cellsH > 24 ? 24 : cellsH;
                        itemGrids![0].Properties!.CellsV = cellsV > 13 ? 14 : cellsV;

                        if (itemId == "5c0a840b86f7742ffa4f2482")
                        {
                            itemGrids![0].Properties!.Filters = [new() { Filter = [new("54009119af1c881c07000029")], ExcludedFilter = [] }];  //物品存放限制无
                        }
                        if (itemId == "5b6d9ce188a4501afc1b2b25")
                        {
                            //可存放物品添加弹药箱、弹匣箱、T H I C C/武器箱、手枪收纳箱、刀具
                            itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("5aafbde786f774389d0cbc0f"), new("5c127c4486f7745625356c13"), new("5b6d9ce188a4501afc1b2b25"), new("59fb023c86f7746d0d4b423c"), new("567143bf4bdc2d1a0f8b4567"), new("5447e1d04bdc2dff2f8b4567")]);
                        }
                        if (itemId == "59fb023c86f7746d0d4b423c")
                        {
                            itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("59fb023c86f7746d0d4b423c")]);  //可存放物品添加武器箱
                        }
                        if (itemId == "67600929bd0a0549d70993f6")
                        {
                            itemGrids![0].Properties!.Filters!.FirstOrDefault()!.Filter!.UnionWith([new("67600929bd0a0549d70993f6")]);  //可存放物品添加防弹插板箱 
                        }
                    }
                    #endregion

                }
                #endregion

                #region 物品堆叠
                #region 钱堆叠
                if (itemData.Parent == "543be5dd4bdc2deb348b4569")
                {
                    itemProperties!.StackMaxSize = 100000000;  //最大堆叠数量
                    itemProperties!.StackMinRandom *= 3;       //游戏中刷出的钱-最小上限
                    itemProperties!.StackMaxRandom *= 3;       //游戏中刷出的钱-最大上限
                }
                #endregion

                #region 子弹 堆叠10000发 根据不同穿透设置不同背景色
                if (itemData.Parent == "5485a8684bdc2da71d8b4567")
                {
                    itemProperties!.StackMaxSize = 10000;       //最大堆叠数量
                    itemProperties.StackMinRandom *= 3;         //刷新数-最小上限
                    itemProperties.StackMaxRandom *= 3;         //刷新数-最大上限
                    var pen = itemProperties.PenetrationPower;
                    itemProperties.BackgroundColor =
                        pen > 60 ? "red" :                      //SuperHighPen  红
                        pen > 50 ? "violet" :                   //HighPen       紫
                        pen > 40 ? "yellow" :                   //MedHighPen    黄
                        pen > 30 ? "blue" :                     //MedPen        蓝
                        pen > 20 ? "green" :                    //LowMedPen     绿
                        "grey";                                 //LowPen        灰
                }
                #endregion

                #region 榴弹|燃烧照明信号弹|反应式信号弹 堆叠数量
                if (itemId == "62389ba9a63f32501b1b4451"            //燃烧信号弹 红
                    || itemId == "62389bc9423ed1685422dc57"         //信号弹 白
                    || itemId == "62389be94d5d474bf712e709"         //信号弹 黄
                    || itemId == "62389aaba63f32501b1b444f"         //信号弹 绿
                    || itemId == "635267f063651329f75a4ee8"         //信号弹 acidgreen
                    || itemId == "6217726288ed9f0845317459"         //反应式信号弹 绿
                    || itemId == "62178c4d4ecf221597654e3d"         //反应式信号弹 红
                    || itemId == "62178be9d0050232da3485d9"         //反应式信号弹 白
                    || itemId == "6217726288ed9f0845317459"         //反应式信号弹 黄
                    || itemId == "5656eb674bdc2d35148b457c"         //40毫米VOG-25
                    || itemId == "5ede474b0c226a66f5402622"         //M381
                    || itemId == "5ede475339ee016e8c534742"         //M576
                    || itemId == "5ede475b549eed7c6d5c18fb"         //M386
                    || itemId == "5ede4739e0350d05467f73e8"         //M406
                    || itemId == "5ede47405b097655935d7d16"         //M441
                    || itemId == "5f0c892565703e5c461894e9")        //M433
                {
                    itemProperties!.StackMaxSize = 500;             //物品堆叠数
                    itemProperties.StackMinRandom = 10;             //游戏中刷出的该物资-最小堆叠上限
                    itemProperties.StackMaxRandom = 200;            //同上-最大堆叠上限
                }
                #endregion 
                #endregion

                #region 物品 使用次数/总回复量/点数/资源量

                //防弹衣维修套件 || 武器维修套件
                if (itemId == "591094e086f7747caa7bb2ef" || itemId == "5910968f86f77425cf569c32")
                {
                    itemProperties!.MaxRepairResource *= 5;                                                 //维修套件点数*5倍
                }


                //急救包 | 药品 | 医疗用品
                if (itemData.Parent == "5448f39d4bdc2d0a728b4568" || itemData.Parent == "5448f3a14bdc2d27728b4569" || itemData.Parent == "5448f3ac4bdc2dce718b4569")
                {
                    // itemProperties.MaxResource *= 2;                                                     //资源量，如食物/饮料/油桶/过滤器等
                    itemProperties!.MedUseTime = Math.Round((itemProperties.MedUseTime ?? 0) * 0.3);          //使用时间 不能太短，会导致AI-2用不了
                    itemProperties.MaxHpResource = itemProperties.MaxHpResource * 2;                        //使用次数/总回复量
                    itemProperties.HpResourceRate = Math.Round((itemProperties.HpResourceRate ?? 0) * 4);     //单次回复量
                }


                //钥匙可使用次数（机械钥匙/电子钥匙）
                if ((itemData.Parent == "5c99f98d86f7745c314214b3" || itemData.Parent == "5c164d2286f774194c5e69fa") && itemProperties!.MaximumNumberOfUsage != null)
                {
                    itemProperties.MaximumNumberOfUsage *= 5;                                               //倍数，改成0无次数限制
                }

                //燃料桶||FP-100
                if (itemData.Parent == "5d650c3e815116009f6201d2" || itemData.Parent == "5d1b2f3f86f774252167a52c")
                {
                    itemProperties!.MaxResource *= 2;
                }

                #endregion

                #region 维修包修理不掉最大耐久
                //所有武器/护甲/插板 用维修包修理不掉最大耐久
                if ((itemProperties!.MinRepairKitDegradation > 0 || itemProperties.MaxRepairKitDegradation > 0) && true)
                {
                    itemProperties.MinRepairKitDegradation = 0;
                    itemProperties.MaxRepairKitDegradation = 0;
                    itemProperties.MinRepairDegradation = 0;
                    itemProperties.MaxRepairDegradation = 0;

                    /* BaseMalfunctionChance（武器故障概率）
                    Chambers【枪膛（也是修改子弹兼容的地方）】
                    Ergonomics【人体工程学（人机）】
                    IronSightRange【机瞄射程（一般都没用，不用改）】
                    SightingRange【视距（一般都没用，不用改）】
                    IsAlwaysAvailableForInsurance（是否永久被投保，其他大部分物品也适用（免费））
                    ItemSound（武器声音，一般不改）
                    MaxRepairDegradation（最大武器修复损坏）
                    MinRepairDegradation（最小武器修复损坏）
                    RecoilAngle（后坐力角度）
                    RecoilCenter（后坐力方向）
                    RecoilForceBack（水平方向后坐力）
                    RecoilForceUp（垂直方向后坐力）
                    Recoil（后坐力）
                    Weight（重量）
                    RepairCost（维修成本）
                    Slots（武器插槽）
                    bFirerate（武器射速）
                    bEffDist（有效射程）
                    weapFireType（开火类型） */
                }
                #endregion

                #region 装备
                #region 头盔
                if (false && itemData.Parent == "5a341c4086f77401f2541505")
                {
                    itemProperties.BlocksEarpiece = false;       //和耳机是否冲突
                    itemProperties.BlocksEyewear = false;        //和眼部装备是否冲突

                    itemProperties.SpeedPenaltyPercent = 0;      //移动速度影响%
                    itemProperties.MousePenalty = 0;             //转向速度影响%
                    itemProperties.WeaponErgonomicPenalty = 0;   //人机工效%
                    // BlocksEarpiece   //和耳机是否冲突
                    // BlocksEyewear    //和眼部装备是否冲突
                    // BlocksHeadwear   //和头部装备是否冲突
                    // BlocksFaceCover  //和面部装备是否冲突
                }
                #endregion

                #region 胸挂 || 护甲
                if (itemData.Parent == "5448e5284bdc2dcb718b4567" || itemData.Parent == "5448e54d4bdc2dcc718b4568")
                {
                    if (itemData.Parent == "5448e5284bdc2dcb718b4567")
                    {
                        itemProperties.BlocksArmorVest = false;     //和护甲是否冲突(兼容护甲)
                    }

                    //循环Slots _props.filters[0].locked = false 护甲下的内置插板被锁定，

                    if (false)  //是否去负面效果
                    {
                        itemProperties.SpeedPenaltyPercent = 0;     //移动速度影响%
                        itemProperties.MousePenalty = 0;            //转向速度影响%
                        itemProperties.WeaponErgonomicPenalty = 0;  //人机工效%
                    }
                }
                #endregion

                #region 插板
                if (false && itemData.Parent == "644120aa86ffbe10ee032b6f")
                {
                    itemProperties.Durability *= 2;     //护甲耐久
                    itemProperties.MaxDurability *= 2;  //最大护甲耐久
                    itemProperties.ArmorClass = 6;      //防弹级别

                    if (false)  //是否去负面效果
                    {
                        itemProperties.SpeedPenaltyPercent = 0;     //移动速度影响%
                        itemProperties.MousePenalty = 0;            //转向速度影响%
                        itemProperties.WeaponErgonomicPenalty = 0;  //人机工效%
                    }
                }
                #endregion

                #region 热成像 T-7
                if (itemData.Parent == "5d21f59b6dbe99052b54ef83")
                {
                    itemProperties.DepthFade = 0;
                    itemProperties.RoughnessCoef = 0;
                    itemProperties.SpecularCoef = 1.1;       //镜面反射系数
                    itemProperties.MainTexColorCoef = 0.25;  //主纹理颜色系数
                    itemProperties.MinimumTemperatureValue = 0.35;   //最低温度
                    itemProperties.RampShift = 0;
                    itemProperties.HeatMin = 0.55;
                    itemProperties.ColdMax = 0.462;
                    itemProperties.IsNoisy = false;          //噪点
                    itemProperties.NoiseIntensity = 0;       //噪点大小
                    itemProperties.IsFpsStuck = false;
                    itemProperties.IsGlitch = false;
                    itemProperties.IsMotionBlurred = false;  //动态模糊
                    itemProperties.Mask = "Thermal";         //视野模式 默认"Thermal"
                    itemProperties.MaskSize = 5;             //视野大小
                    itemProperties.IsPixelated = false;
                    itemProperties.PixelationBlockCount = 256;
                }
                #endregion

                #region 夜视仪
                if (itemData.Parent == "5a2c3a9486f774688b05e574")
                {
                    itemProperties.Intensity = 0.65;
                    itemProperties.Mask = "Anvis";
                    itemProperties.MaskSize = 3;
                    itemProperties.NoiseIntensity = 0;
                    itemProperties.NoiseScale = 0;
                    itemProperties.Color = new Color() { R = 83, G = 255, B = 69, A = 254 };
                    itemProperties.DiffuseIntensity = 0.1;
                    itemProperties.HasHinge = true;
                }
                #endregion 
                #endregion

                #region 武器

                //SP-81信号枪添加弹药
                if (itemId == "620109578d82e67e7911abf2")
                {
                    itemProperties.Chambers.ToList()[0].Properties.Filters.ToList()[0].Filter.UnionWith([new("66d97834d2985e11480d5c1e"), new("675ea4891b2579e8fe0250aa"), new("66d9f3047b82b9a9aa055d81")]);
                }

                #region 弹匣容量
                if (modConfig.Items_Magazine_Multiplier > 0
                    && (itemData.Parent == "5448bc234bdc2d3c308b4569"// || itemData.Parent == "610720f290b75a49ff2e5e25"
                    ) && itemId != "610720f290b75a49ff2e5e25")  //所有父级为弹匣或弹巢的物品
                {
                    if (itemId == "5fc23426900b1d5091531e15"        //Mk-18 10
                        || itemId == "673cbdfad0453ba50c0f76d6"     //M10 .338 LM
                        || itemId == "628120fd5631d45211793c9f"     //AXMC .338 LM
                        || itemId == "67d418d0ffb910d21f04720e"     //M82A1 .50 BMG 10 发弹匣
                        || itemId == "559ba5b34bdc2d1f1a8b4582"     //SV-98聚合物
                        || itemId == "5df25b6c0b92095fd441e4cf"     //T-5000 5发
                        || itemId == "5888988e24597752fe43a6fa"     //DVL-10
                        || itemId == "5ae0973a5acfc4001562206c"     //莫辛标准4发
                        || itemId == "5bae13ded4351e44f824bf38")    //AA762R 02 莫辛10发
                    {
                        if (modConfig.Items_Magazine_Multiplier == 1) itemProperties.Cartridges!.ToList()[0].MaxCount += 10;   //弹匣容量+10
                        itemProperties.Ergonomics += 15;                 //人机工效额外+15
                    }
                    else
                    {
                        itemProperties.Ergonomics += 1;     //人机工效
                    }
                    itemProperties.Cartridges!.ToList()[0].MaxCount *= modConfig.Items_Magazine_Multiplier; //弹匣容量
                }
                #endregion

                #region 下挂式榴弹发射器
                if (itemId == "6357c98711fb55120211f7e1" || itemId == "62e7e7bbe6da9612f743f1e0")   //M203||GP-25
                {
                    itemProperties!.BackgroundColor = "violet";     //背景色紫罗兰色
                    itemProperties.ConflictingItems = [];           //冲突的物品名单
                    itemProperties.Ergonomics += 15;                //人机工效额外+15
                }
                #endregion

                #region 前握把
                if (itemId == "5c1bc5612e221602b5429350"        //Zenit RK-1
                            || itemId == "5c1cd46f2e22164bef5cfedb"     //Zenit RK-1 B-25U 斜握
                            || itemId == "5c1bc5af2e221602b412949b"     //Zenit RK-2前握把
                            || itemId == "5b057b4f5acfc4771e1bd3e9"     //SE-5
                            || itemId == "655df24fdf80b12750626d0a"     //SE-5 FDE
                            || itemId == "588226dd24597767ad33f789"     //AFG FDE
                            || itemId == "588226d124597767ad33f787"     //AFG Black
                            || itemId == "5fce0cf655375d18a253eff0"     //RVG FDE
                            || itemId == "5a7dbfc1159bd40016548fde"     //CQR
                            || itemId == "59f8a37386f7747af3328f06")    //Fortis Shift
                {
                    itemProperties.BackgroundColor = "violet";       //背景色紫罗兰色
                    itemProperties.Recoil -= 1;                      //后坐力额外-1%
                    itemProperties.Ergonomics += 10;                 //人机工效额外+10
                }
                #endregion

                #region 测距仪和手枪式握把
                if (itemId == "61605d88ffa6e502ac5e7eeb"        //Wilcox RAPTAR ES Tactical测距仪
                    || itemId == "6113cce3d92c473c770200c7"     //F1 St2
                    || itemId == "6113cc78d3a39d50044c065a"     //F1 St2 PC
                    || itemId == "5d15cf3bd7ad1a67e71518b2"     //Magpul MOE AR-15手枪式握把 FDE
                    || itemId == "5b07db875acfc40dc528a5f6"     //TD120001 AR-15手枪式镂空握把
                    || itemId == "6087e663132d4d12c81fd96b"     //AGS-74
                    || itemId == "59db3a1d86f77429e05b4e92"     //Naroh Arms GRAL-S AR-15兼容手枪式握把
                    || itemId == "5d025cc1d7ad1a53845279ef"     //HK Ergo PSG-1型 AR-15系列手枪式握把
                                                                // || itemId == "61605d88ffa6e502ac5e7eeb"
                )
                {
                    itemProperties.BackgroundColor = "violet";       //背景色紫罗兰色
                    // itemProperties.Recoil -= 1;                       //后坐力额外-1%
                    // itemProperties.Ergonomics += 5;                  //人机工效额外+5
                }
                #endregion

                #region 膛口：消焰&制退/消音 || 枪托 || 倍镜 || 热成像 || 拉机柄
                if (itemId == "615d8f8567085e45ef1409ca"        //AK Hexagon "Wafflemaker"5.45x39声音抑制器     Waffle
                || itemId == "615d8f5dd92c473c770212ef"     //AK Hexagon "Reactor" 5.45x39枪口制退器        Reactor
                || itemId == "60926df0132d4d12c81fd9df"     //SilencerCo SAKER ASR 556 5.56x45抑制器        SAKER ASR 556
                || itemId == "609269c3b0e443224b421cc1"     //SilencerCo ASR 51T 5.56x45消焰器              ASR 5.56x45
                || itemId == "626673016f1edc06f30cf6d5"     //KAC QDC 5.56x45消音器                         QDC 556
                || itemId == "638612b607dfed1ccb7206ba"     //AR-15 Griffin Armament M4SD-K 5.56x45消音器   M4SD-K

                || itemId == "5dfa3d2b0dee1b22f862eade"     //KAC PRS QDC 7.62x51声音抑制器                 PRS QDC
                || itemId == "6130c43c67085e45ef1405a1"     //KAC QDC 7.62x51膛口制退器套组                 QDC 762

                || itemId == "63877c99e785640d436458ea"     //AWC Thor PSR XL多口径消音器                   Thor PSR
                || itemId == "612e0d81290d254f5e6b291a"     //AWC PSR .338 LM膛口制退器                     PSR 338
                || itemId == "62811fa609427b40ab14e765"     //AI .338 LM战术声音抑制器                      TSM .338LM
                || itemId == "62812081d23f207deb0ab216"     //AI .338 LM战术型枪口制退器                    TMB 338LM
                || itemId == "673f3ef1259f5945d70e43a8"     //Ase Utra BoreLock .338 LM制退器               BoreLock .338
                || itemId == "673f0a38259f5945d70e43a6"     //Ase Utra SL7i-BL BoreLock .338 LM消音器       SL7i-BL .338
                || itemId == "673f0a9370a3ddcf0d0ee0b8"     //Sako TRG PGM Precision .338 LM消音器          PGM .338
                || itemId == "673f0b36536d64240f01acd6"     //CGS Hekate DT .338 LM消音器                   Hekate DT .338

                || itemId == "5c793fc42e221600114ca25d"     //高级缓冲管                                    红管
                || itemId == "5c793fb92e221644f31bfb64"     //Advanced管                                   黑管

                || itemId == "5bc09a18d4351e003562b68e"     //Magpul MBUS Gen.2照门                         MBUS照门
                || itemId == "5c18b9192e2216398b5a8104"     //Magpul MBUS Gen.2照门 FDE                     MBUS照门
                || itemId == "5bc09a30d4351e00367fb7c8"     //Magpul MBUS Gen.2准星                         MBUS准星
                || itemId == "5c18b90d2e2216152142466b"     //Magpul MBUS Gen.2准星 FDE                     MBUS准星

                || itemId == "5b3b99475acfc432ff4dcbee"     //EOtech Vudu 1-6步枪瞄准镜                    Vudu 1-6x24
                || itemId == "6567e7681265c8a131069b0f"     //SIG TANGO6T 1-6x24 30毫米瞄准镜              TANGO6T
                || itemId == "617151c1d92c473c770214ab"     //Schmidt & Bender PM II 1-8x24瞄准镜          PM II 1-8x24
                || itemId == "618ba27d9008e4636a67f61d"     //Vortex Razor HD Gen.2 1-6x24步枪瞄准镜       Razor HD Gen.2
                || itemId == "62850c28da09541f43158cca"     //Schmidt & Bender PM II 5-25x56瞄准镜         PM II 5-25
                || itemId == "676175789dcee773150c6925"     //Leupold Mark 5HD 5-25x56mm 35mm步枪瞄准镜     Mark 5HD 5-25x56

                || itemId == "59f9d81586f7744c7506ee62"     //Vortex Razor AMG UH-1全息瞄具                UH-1
                || itemId == "60a23797a37c940de7062d02"     //SIG Romeo 8T反射式瞄具                       Romeo8T
                || itemId == "655f13e0a246670fb0373245"     //Wilcox BOSS Xe反射式瞄具                     BOSS Xe
                                                            // || itemId == "58491f3324597764bc48fa02"     //Eotech XPS3-0全息瞄具                        XPS3-0
                || itemId == "584924ec24597768f12ae244"     //Eotech XPS3-2全息瞄具                        XPS3-2
                || itemId == "558022b54bdc2dac148b458d"     //Eotech EXPS3全息瞄准镜                       EXPS3

                || itemId == "5c0558060db834001b735271"     //GPNVG-18夜视仪                               GPNVG-18
                || itemId == "5c110624d174af029e69734c"     //T7夜视仪基座热成像目镜                        T-7
                || itemId == "5a1eaa87fcdbcb001865f75e"     //Trijicon REAP-IR热成像步枪瞄准镜              REAP-IR
                || itemId == "67641b461c2eb66ade05dba6"     //Cyclone Shakhin 3.7x 热成像瞄准镜             Shakhin
                || itemId == "5d1b5e94d7ad1a2b865a96b0"     //FLIR RS-32 2.25-9x 35毫米 60Hz热成像          RS-32
                || itemId == "63fc44e2429a8a166c7f61e6"     //Armasight Zeus-Pro 640 2-16x50热成像瞄准镜    ZeusPro 640
                || itemId == "6478641c19d732620e045e17"     //SIG Sauer ECHO1 30赫兹反射式热成像瞄准镜       ECHO1

                || itemId == "5f633ff5c444ce7e3c30a006"     //Avalanche Mod.2 AR-15拉机柄               AR-15拉机柄
                || itemId == "5b2240bf5acfc40dc528af69"     //Raptor AR-15拉机柄                        Raptor拉机柄
                || itemId == "5d44334ba4b9362b346d1948"     //Raptor AR-15拉机柄 Grey                   Raptor拉机柄
                )
                {
                    itemProperties.BackgroundColor = "violet";       //背景色紫罗兰色
                    itemProperties.Ergonomics += 1;                  //人机工效额外+1
                                                                     // itemProperties.Recoil -= 1;                   //后坐力额外-1%
                                                                     // itemProperties.Ergonomics += 5;               //人机工效额外+5
                }
                #endregion

                #region 去除 瞄准镜的基座导致的尺寸上+1格
                if (itemId == "5a37ca54c4a282000d72296a"        //JP 30毫米环形基座
                            || itemId == "61713cc4d8e3106d9806c109"     //Recknagel Era-Tac 34毫米环形基座
                            || itemId == "6171407e50224f204c1da3c5"     //Recknagel Era-Tac 30毫米环形基座
                            || itemId == "5b2389515acfc4771e1be0c0"     //Burris AR- P.E.P.R. 30毫米环形基座
                            || itemId == "5aa66c72e5b5b00016327c93"     //Nightforce MagMount Multimount 34毫米一体式导轨基座
                        )
                {
                    itemProperties.ExtraSizeUp = 0;             //尺寸改变 上:+1 改为0
                }
                #endregion

                #endregion

                #region 超级针剂
                if (modConfig.Items_Stimulator_Enable && itemId == "5ed5166ad380ab312177c100")
                {
                    logger.LogWithColor("已启用  超级针剂", LogTextColor.Yellow);
                    chinese!.AddTransformer(lazyloadedLocaleData =>
                    {
                        lazyloadedLocaleData!["5ed5166ad380ab312177c100 Name"] = "肾好-肾宝";
                        lazyloadedLocaleData["5ed5166ad380ab312177c100 ShortName"] = "肾宝";
                        lazyloadedLocaleData["5ed5166ad380ab312177c100 Description"] = "男人要肾好，就要扎肾宝，扎了以后，比刘翔快，比姚明高，一针提神醒脑，两针永不疲劳，三针长生不老，哦~耶，肾宝，手感好极了。";
                        return lazyloadedLocaleData;
                    });

                    SuperBuffs.Buff_Duration = 1800;
                    var superBuffs = new SuperBuffs().AllBuffs;
                    databaseService.GetTables().Globals.Configuration.Health.Effects.Stimulator.Buffs["BuffsSuper"] = superBuffs;
                    itemProperties.BackgroundColor = "violet";
                    itemProperties.StimulatorBuffs = "BuffsSuper";
                    itemProperties.EffectsHealth = new Dictionary<HealthFactor, EffectsHealthProperties>() {
                        { HealthFactor.Energy, new EffectsHealthProperties { Value = -5 } } ,
                        { HealthFactor.Hydration, new EffectsHealthProperties { Value = -5 } }
                    };

                    itemProperties.EffectsDamage = new Dictionary<DamageEffectType, EffectsDamageProperties>
                    {
                        { DamageEffectType.LightBleeding, new EffectsDamageProperties {//止住多处轻微出血
                            Delay = 0,              //延迟时间
                            Duration = 0,           //持续时间
                            FadeOut = 0,            //淡出
                            Cost = 1,               //成本-消耗回复量
                            HealthPenaltyMin = 0,
                            HealthPenaltyMax = 0
                        } },
                        { DamageEffectType.HeavyBleeding, new EffectsDamageProperties {//止住多处大出血
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0,
                            Cost = 1,
                            HealthPenaltyMin = 0,
                            HealthPenaltyMax = 0
                        } },
                        { DamageEffectType.Fracture, new EffectsDamageProperties {  //移除骨折状态
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0,
                            Cost = 1
                        } },
                        { DamageEffectType.DestroyedPart, new EffectsDamageProperties { //手术 移除1个损坏(黑掉)的身体部位
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0,
                            HealthPenaltyMin = 0,   //手术生命值惩罚最小值
                            HealthPenaltyMax = 0    //最大值
                        } },
                        { DamageEffectType.Contusion, new EffectsDamageProperties {//移除挫伤状态
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0,
                            Cost = 0
                        } },
                        { DamageEffectType.RadExposure, new EffectsDamageProperties {//移除辐射暴露状态
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0,
                            Cost = 0,
                            HealthPenaltyMin = 0,
                            HealthPenaltyMax = 0
                        } },
                        { DamageEffectType.Pain, new EffectsDamageProperties {//移除疼痛状态
                            Delay = 0,
                            Duration = 120,
                            FadeOut = 1
                        } },
                        { DamageEffectType.Intoxication, new EffectsDamageProperties {//移除毒性状态
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0
                        } },
                        { DamageEffectType.LethalIntoxication, new EffectsDamageProperties {//移除剧毒状态
                            Delay = 0,
                            Duration = 0,
                            FadeOut = 0
                        } }
                    };
                }
                #endregion

                #region 空间戒指
                if (modConfig.Items_Ring_Enable && itemId == "5d235a5986f77443f6329bc6")
                {
                    logger.LogWithColor("已启用  空间戒指", LogTextColor.Yellow);

                    chinese!.AddTransformer(lazyloadedLocaleData =>
                    {
                        lazyloadedLocaleData!["5d235a5986f77443f6329bc6 Name"] = "空间戒指";
                        lazyloadedLocaleData["5d235a5986f77443f6329bc6 ShortName"] = "纳戒";
                        lazyloadedLocaleData["5d235a5986f77443f6329bc6 Description"] = "须弥纳于芥子，戒中暗藏乾坤\n骷髅炼制而成的指环，可随意收纳物品。";
                        return lazyloadedLocaleData;
                    });
                    itemData.Parent = new("5795f317245977243854e041");
                    itemProperties.Weight = -100;                   //负重
                    itemProperties.HideEntrails = true;             //隐藏内部结构 不知道啥意思，貌似容器都为true，其他为false
                    itemProperties.CanPutIntoDuringTheRaid = true;  //能否在战局中放入物品,不设置则只能取出无法放入
                    itemProperties.IsAlwaysAvailableForInsurance = true;    //能否投保
                    itemProperties.Grids = [new() {
                        Name = "Ring",
                        Id = "5d235bb686f77443f433127a",
                        Parent = "5d235a5986f77443f6329bc6",
                        Prototype = "55d329c24bdc2d892f8b4567",
                        Properties = new GridProperties
                        {
                            CellsH = 7,
                            CellsV = 7,
                            IsSortingTable = false,
                            MaxCount = 0,
                            MaxWeight = 0,
                            MinCount = 0,
                            Filters = [new(){ ExcludedFilter = [new("5448bf274bdc2dfc2f8b456a")], Filter = [new("54009119af1c881c07000029")] }]
                        }
                    }];

                    Items["55d7217a4bdc2d86028b456d"].Properties!.Slots!.ToList().Find(o => o.Name == "Backpack")!.Properties!.Filters!.ToList()[0].Filter!.Add(itemId);          //背包 可以放空间戒指
                    Items["55d7217a4bdc2d86028b456d"].Properties!.Slots!.ToList().Find(o => o.Name == "ArmBand")!.Properties!.Filters!.ToList()[0].Filter!.Add(itemId);           //臂带
                    Items["55d7217a4bdc2d86028b456d"].Properties!.Slots!.ToList().Find(o => o.Name == "TacticalVest")!.Properties!.Filters!.ToList()[0].Filter!.Add(itemId);      //战术胸挂
                    Items["55d7217a4bdc2d86028b456d"].Properties!.Slots!.ToList().Find(o => o.Name == "SecuredContainer")!.Properties!.Filters!.ToList()[0].Filter!.Add(itemId);  //安全箱位置
                }
                #endregion

                #region 玩具枪弹药练负重
                if (itemId == "6601546f86889319850bd566")
                {
                    itemProperties!.Weight = 1;   //20x1毫米塑料片 1个1kg
                }
                #endregion

            }


        }
        #endregion


        #region EditHideout 藏身处修改
        /// <summary>
        /// 藏身处修改
        /// </summary>
        private void EditHideout()
        {
            if (!modConfig.Hideout_Enable) return;
            logger.LogWithColor("已启用  藏身处修改", LogTextColor.Yellow);
            var hideout = databaseService.GetTables().Hideout;

            //健身房锻炼
            hideout.Qte[0].QuickTimeEvents!.ForEach(x => { x.SuccessCoordinates = new() { X = (float)1, Y = (float)0.01 }; x.MovementSpeed = 2; }); //缩圈范围和速度
            hideout.Qte[0].Results![QteEffectType.finishEffect].RewardEffects![0].Time = 300;   //肌肉酸痛时间 由24h改成5m
            //hideout.Qte[0].Results[QteEffectType.singleSuccessEffect].RewardEffects[0].LevelMultipliers = [];  //每次锻炼获得的奖励

            //藏身处建筑建造时间
            hideout.Areas.SelectMany(a => a.Stages?.Values!).Where(x => x.ConstructionTime > 0).ToList().ForEach(stage => stage.ConstructionTime = 3);

            //藏身处生产时间
            hideout.Production.Recipes!.ForEach(x => { x.ProductionTime = Math.Round((x.ProductionTime ?? 0) * 0.01); });

            //邪教圈生产时间
            var hideoutConfig = configServer.GetConfig<HideoutConfig>();
            hideoutConfig.CultistCircle.CraftTimeThresholds = [new() { Min = 1, Max = 99999999, CraftTimeSeconds = 30 }];

            //Scav宝箱
            List<ScavRecipe> ScavRecipeList = new List<ScavRecipe> {
                new() { Id = new("674962b9114ebc177a111e79"), ProductionTime = 7700, Requirements = [new() { TemplateId = "62a0a124de7ac81993580542", Count = 1, IsFunctional = false, IsEncoded = false, Type = "Item" }], EndProducts = new() { Common = new() { Min = 1, Max = 1 }, Rare = new() { Min = 1, Max = 3 }, Superrare = new() { Min = 1, Max = 5 } } },  //地形调查地图：有地图才好跑图
                new() { Id = new("674962c30dd433a2d8dcdf4e"), ProductionTime = 25200, Requirements = [new() { TemplateId = "59faff1d86f7746c51718c9c", Count = 1, IsFunctional = false, IsEncoded = false, Type = "Item" }], EndProducts = new() { Common = new() { Min = 0, Max = 0 }, Rare = new() { Min = 0, Max = 0 }, Superrare = new() { Min = 5, Max = 8 } } },  //实体比特币：有钱能使scav推磨
                new() { Id = new("674962caeb14198e708fdf58"), ProductionTime = 21600, Requirements = [new() { TemplateId = "62a09cb7a04c0c5c6e0a84f8", Count = 1, IsFunctional = false, IsEncoded = false, Type = "Item" }, new() { TemplateId = "5c94bbff86f7747ee735c08f", Count = 1, IsFunctional = false, IsEncoded = false, Type = "Item" }], EndProducts = new() { Common = new() { Min = 0, Max = 0 }, Rare = new() { Min = 1, Max = 2 }, Superrare = new() { Min = 4, Max = 6 } } },  //记者证+钥匙卡：前线记者为你跑腿
                new() { Id = new("676cff8995643f14ea47d9f3"), ProductionTime = 1314, Requirements = [new() { TemplateId = "5449016a4bdc2d6f028b456f", Count = 10000, IsFunctional = false, IsEncoded = false, Type = "Item" }], EndProducts = new() { Common = new() { Min = 0, Max = 0 }, Rare = new() { Min = 1, Max = 3 }, Superrare = new() { Min = 1, Max = 4 } } }   //卢布兑换：1314秒产出奖励
            };
            hideout.Production.ScavRecipes!.AddRange(ScavRecipeList);   //添加Scav宝箱配方
            hideout.Production.ScavRecipes.ForEach(x => { x.ProductionTime = Math.Round((x.ProductionTime ?? 0) * 0.01); });    //Scav宝箱生产时间改为原来的1%

        }
        #endregion


        #region EditConfig 服务器配置参数修改
        /// <summary>
        /// 服务器配置参数修改
        /// </summary>
        private void EditConfig()
        {
            if (!modConfig.Config_Enable) return;
            logger.LogWithColor("已启用  服务器配置参数修改", LogTextColor.Yellow);
            var Globals = databaseService.GetTables().Globals;      //全局变量

            #region Globals相关参数
            Globals.Configuration.RestrictionsInRaid = [];          //去除PMC战局携带限制(如钱、比特币等)
            Globals.Configuration.SavagePlayCooldown = 0;           //Scav模式冷却时间
            Globals.Configuration.SavagePlayCooldownNdaFree = 0;    //SCAV剩余冷却时间
            Globals.Configuration.SavagePlayCooldownDevelop = 0;    //Scav冷却缩减时间

            //Globals.Configuration.GlobalItemPriceModifier = 1;
            //Globals.Configuration.GlobalLootChanceModifier = 0.2;

            Globals.Configuration.BaseLoadTime = 0.05;              //压弹速度 默认0.85
            Globals.Configuration.BaseUnloadTime = 0.05;            //卸弹速度 默认0.3
            Globals.Configuration.BaseCheckTime = 0.8;              //检查弹匣速度 默认3

            Globals.Configuration.Stamina.BaseRestorationRate *= 1.5;   //耐力基础恢复速度  默认4.5  绿条
            Globals.Configuration.Stamina.Capacity *= 1.5;          //耐力上限             默认115
            Globals.Configuration.Stamina.HandsCapacity *= 1.5;     //双手耐力上限         默认80  蓝条
            Globals.Configuration.Stamina.HandsRestoration *= 1.5;  //双手耐力基础恢复速度  默认2.1
            Globals.Configuration.Stamina.AimConsumptionByPose = new XYZ { X = 0.15, Y = 0.5, Z = 0.8 };    //不同姿势瞄准消耗 默认{ "x": 0.15, "y": 0.75, "z": 1 }卧姿/蹲姿/站姿
            //Globals.Configuration.Stamina.BaseOverweightLimits = new XYZ { X = 26, Y = 77, Z = 0 };         //基础超重限制

            Globals.Configuration.SkillsSettings.SkillProgressRate = 2;            //全局技能成长速度 默认0.4
            Globals.Configuration.SkillsSettings.WeaponSkillProgressRate = 2;      //武器技能成长速度 默认1
            Globals.Configuration.SkillsSettings.CovertMovement.MovementAction = 2.5;  //隐蔽行动 静步时获得的技能点 默认0.025
            /* Capacity: 耐力
            SprintDrainRate: 冲刺消耗
            JumpConsumption: 跳跃消耗
            BaseRestorationRate: 耐力 基本恢复率
            GrenadeHighThrow: 手榴弹高投消耗
            GrenadeLowThrow: 手榴弹低投消耗
            AimDrainRate: 瞄准消耗速率
            AimRangeFinderDrainRate: 瞄准屏息消耗速率
            OxygenCapacity:氧气容量（数值越大，越不容易发出喘息声）
            OxygenRestoration: 氧气恢复
            AimingSpeedMultiplier: 瞄准速度倍增器
            WalkVisualEffectMultiplier: 步行视觉效果乘数
            HandsCapacity: 手部耐力
            HandsRestoration: 手部耐力恢复
            ProneConsumption: 俯卧位消耗
            BaseHoldBreathConsumption: 基础屏气消耗
            SkillBoostPercent:技能提升百分比
            WeaponSkillRecoilBonusPerLevel 每级武器技能后坐力加成
            RecoilAction: 后坐力动作（跟“后坐力控制”技能有关 升级变快）
            WeaponSkillProgressRate 武器技能提升率
            SkillMinEffectiveness 技能最低有效性
            SkillProgressRate 技能进度
            SkillFatiguePerPoint 技能疲劳（相当于技能点获取，0为无上限）
            SkillPointsBeforeFatigue:疲劳前技能点 */

            #endregion

            #region 跳蚤市场参数修改
            //logger.LogWithColor("已启用  跳蚤市场参数修改", LogTextColor.Yellow);
            var ragfairConfig = configServer.GetConfig<RagfairConfig>();

            Globals.Configuration.RagFair.MinUserLevel = 1;             //跳蚤市场解锁等级
            //Globals.Configuration.RagFair.IsOnlyFoundInRaidAllowed = false; //跳蚤市场是否带✓才允许上架(有的游戏版本默认是true)
            Globals.Configuration.RagFair.MaxActiveOfferCount = [new() { Count = 15, CountForSpecialEditions = 16, From = -1000, To = 10000 }];  //跳蚤市场报价单数量限制（声望-10000~10000）
            foreach (var item in Globals.Configuration.RagFair.ItemRestrictions)    //跳蚤市场物品上架数量限制
            {
                item.MaxFlea *= 10;
                item.MaxFleaStacked *= 10;
            }

            ragfairConfig.Sell.Fees = true;                                     //出售是否要费用
            ragfairConfig.Sell.Time = new() { Min = 0, Max = 1 };               //售出时间范围(分钟)最低
            ragfairConfig.Sell.Chance.Base = 100;                               //售出概率
            ragfairConfig.Sell.Chance.MinSellChancePercent = 100;               //售出概率
            ragfairConfig.RunIntervalValues.OutOfRaid = 3;                      //跳蚤市场刷新间隔(秒)战局外 更快卖出
            //ragfairConfig.Dynamic.ShowDefaultPresetsOnly = true;                //是否仅显示默认预设 设置为false报错
            ragfairConfig.Dynamic.OfferItemCount = new() { { "default", new() { Min = 10, Max = 50 } } };   //跳蚤市场单个物品的卖家数量
            ragfairConfig.Dynamic.StackablePercent = new() { Min = 50, Max = 1000 };    //跳蚤市场一个可堆叠物品的一条价格出售的数量
            ragfairConfig.Dynamic.NonStackableCount = new() { Min = 1, Max = 50 };      //不可堆叠的数量
            ragfairConfig.Dynamic.PurchasesAreFoundInRaid = true;               //跳蚤市场购买物品带✓
            ragfairConfig.Dynamic.RemoveSeasonalItemsWhenNotInEvent = false;    //是否季节性活动结束后移除活动物品
            ragfairConfig.Dynamic.Blacklist.EnableBsgList = false;              //是否启用跳蚤市场黑名单
            ragfairConfig.Dynamic.Barter.ItemTypeBlacklist.UnionWith(["65649eb40bf0ed77b8044453", "64b111fe1be308f1800688c1", "64b11c08506a73f6a10f9364"]); //跳蚤市场以物换物的黑名单 添加内置装甲板

            #endregion

            #region 日常任务和游戏任务

            var questConfig = configServer.GetConfig<QuestConfig>();        //日常任务
            for (int i = 0; i < questConfig.RepeatableQuests.Count; i++)    //0 = Daily, 1 = Weekly, 2 = Daily_Savage
            {
                var repeatableQuest = questConfig.RepeatableQuests[i];
                repeatableQuest.NumQuests = 3;                              //日常任务数量
                repeatableQuest.MinPlayerLevel = 1;                         //解锁该类型任务所需最低等级
                repeatableQuest.Types = ["Elimination", "Completion"];      //任务类型，"Elimination","Completion","Exploration" 歼灭，寻物上交，撤离
                //repeatableQuest.RewardBlacklist = [new("59f32c3b86f77472a31742f0"), new("59f32bb586f774757e1e8442")];    //任务奖励黑名单
            }

            /*
             * 任务状态：QuestStatusEnum
             * Locked = 0,              // 时间锁/等级锁，锁定还不能接
             * AvailableForStart = 1,   // 可接受，待开始
             * Started = 2,             // 已接受，已开始
             * AvailableForFinish = 3,  // 可完成
             * Success = 4,             // 已完成
             * Fail = 5,                // 任务失败
             * FailRestartable = 6,     // 失败但可以重试
             * MarkedAsFailed = 7,      // 被标记为失败（比如互斥任务）
             * Expired = 8,             // 时间到期自动失败（可重复任务最常见）
             * AvailableAfter = 9,      // 前置任务未完成，暂时不可用
             */
            var Quests = databaseService.GetTables().Templates.Quests;      //游戏任务
            foreach (var quest in Quests)
            {
                if (quest.Value.Conditions.AvailableForStart != null)                   //开始任务条件
                {
                    foreach (var startCondition in quest.Value.Conditions.AvailableForStart)
                    {
                        if (startCondition.ConditionType == "Quest" && startCondition.AvailableAfter > 0)   //移除接任务的等待时间
                        {
                            startCondition.AvailableAfter = 0;                          //上一个任务结束后等待时间s
                            startCondition.Dispersion = 0;                              //随机分散时间s 如100： AvailableAfter +（-100~100）秒
                        }
                    }
                }
                if (quest.Value.Conditions.AvailableForFinish != null)                  //完成任务条件
                {
                    foreach (var finishCondition in quest.Value.Conditions.AvailableForFinish!)
                    {
                        if (finishCondition.ConditionType == "HandoverItem" || finishCondition.ConditionType == "SellItemToTrader")            //上交战局中找到的物品
                        {
                            finishCondition.Value = finishCondition.Value switch        //需求数量
                            {
                                > 100 => Math.Round((finishCondition.Value ?? 0) * 0.1),    //大于100则减为1/10，下同
                                > 50 => Math.Round((finishCondition.Value ?? 0) * 0.2),
                                > 30 => Math.Round((finishCondition.Value ?? 0) * 0.3),
                                > 10 => Math.Round((finishCondition.Value ?? 0) * 0.5),
                                _ => finishCondition.Value
                            };

                            finishCondition.OnlyFoundInRaid = false;                    //是否为战局中找到的物品（带✓）
                        }

                        if (finishCondition.ConditionType == "CounterCreator")          //计数（杀敌，等）
                        {
                            finishCondition.Value = finishCondition.Value switch        //计数需求
                            {
                                > 50 => Math.Round((finishCondition.Value ?? 0) * 0.2),   //大于50则减为1/5，下同
                                > 30 => Math.Round((finishCondition.Value ?? 0) * 0.3),
                                > 10 => Math.Round((finishCondition.Value ?? 0) * 0.5),
                                _ => finishCondition.Value
                            };
                        }

                        if (finishCondition.PlantTime != null && (finishCondition.ConditionType == "LeaveItemAtLocation" || finishCondition.ConditionType == "PlaceBeacon"))    //安放物品/信标
                        {
                            finishCondition.PlantTime = finishCondition.PlantTime switch        //计时需求
                            {
                                > 20 => Math.Round((finishCondition.PlantTime ?? 0) * 0.2),     //大于20则减为1/5，下同
                                > 10 => Math.Round((finishCondition.PlantTime ?? 0) * 0.3),
                                > 4 => Math.Round((finishCondition.PlantTime ?? 0) * 0.4),
                                _ => finishCondition.PlantTime
                            };
                        }
                    }
                }


            }
            #endregion

            #region 部分任务汉化
            databaseService.GetTables().Locales.Global.TryGetValue("ch", out var chinese);
            chinese!.AddTransformer(lazyloadedLocaleData =>
            {
                lazyloadedLocaleData!["QuestCondition/Elimination/Kill/BotRole/bossKolontay"] = "Kolontay";
                lazyloadedLocaleData!["QuestCondition/Elimination"] = "{resetOnSessionEnd}{kill}{playerPreset}{zone}{enemyPreset}";
                return lazyloadedLocaleData;
            });
            #endregion

            #region 季节性活动
            var seasonalEventConfig = configServer.GetConfig<SeasonalEventConfig>();
            seasonalEventConfig.EnableSeasonalEventDetection = modConfig.Config_SeasonalEvent_Enable;   //是否启用季节性活动
            var halloween = seasonalEventConfig.Events.Find(x => x.Name == "halloween")!;
            if (halloween != null)
            {
                halloween.Enabled = true;   //是否启用万圣节活动
                halloween.StartDay = 28;
                halloween.StartMonth = 10;
                halloween.EndDay = 9;
                halloween.EndMonth = 11;
            }


            #endregion

            #region 商人：保险 维修 出售商品限制 黑商

            #region 保险
            var insuranceConfig = configServer.GetConfig<InsuranceConfig>();
            insuranceConfig.ReturnChancePercent.ToList().ForEach(x => insuranceConfig.ReturnChancePercent[x.Key] = 100);    //保险物品100%返还
            insuranceConfig.SimulateItemsBeingTaken = false;                //关闭模拟物品被拿走
            insuranceConfig.RunIntervalSeconds = 120;                       //运行间隔时间 
            #endregion

            #region 俄商保险及维修
            var traders = databaseService.GetTables().Traders;
            var Prapor = traders["54cb50c76803fa8b248b4571"].Base;          //俄商
            Prapor.Insurance!.MinReturnHour = 0;                            //保险最小返回时间
            Prapor.Insurance.MaxReturnHour = 0;                             //最大返回时间
            Prapor.Repair!.CurrencyCoefficient = 1;                         //维修费用系数，越小越便宜 默认1
            Prapor.Repair.Quality = 0;                                      //维修质量，越小越好 默认1.2，0则不掉耐久 
            #endregion

            #region 商人商品相关
            foreach (var keyValuePair in traders)                           //商人限购商品的限制
            {
                keyValuePair.Value.Assort.Items.ForEach(item =>
                {
                    if (item.Upd == null) return;
                    item.Upd.StackObjectsCount *= 4;    //商品出售数量
                    item.Upd.BuyRestrictionMax *= 4;    //商人限购数量最大值
                });
                /*  traders[t].assort.barter_scheme[items[i]._id] = [[{"count": 100,"_tpl": "5449016a4bdc2d6f028b456f"}]];   //商品购买条件，钱/物，如前面的条件是:全商人所有商品100卢布
                    traders[t].assort.loyal_level_items[items[i]._id] = 1;   //商品信任度等级限制，1代表全商人所有商品1级信任度可买
                    如果需要单独设置某个商人某个商品的购买条件，需要判断商人traders[t]，
                    用物品的id对应traders[t].assort.items._tpl，
                    再用该物品items[i]._id在traders[t].assort.barter_scheme修改购买条件
                    在traders[t].assort.loyal_level_items修改购买所需信任度等级(1,2,3,4)
                */
            }
            var traderConfig = configServer.GetConfig<TraderConfig>();
            traderConfig.PurchasesAreFoundInRaid = true;    //商人处购买物品带✓
            traderConfig.UpdateTimeDefault = 600;           //商人商品刷新时间 默认3600秒
            traderConfig.UpdateTime.Add(new UpdateTime() { Name = "Lightkeeper", TraderId = "638f541a29ffd1183d187f57", Seconds = new MinMax<int>() { Min = 300, Max = 600 } });    //原UpdateTime没有灯塔商人，添加一个避免log
            traderConfig.UpdateTime.ForEach(x => { x.Seconds = new MinMaxBot() { Min = (int)(x.Seconds.Min * 0.05), Max = (int)(x.Seconds.Max * 0.05) }; });  //每个商人商品刷新最大最小时间 
            #endregion

            #region 黑商相关
            traderConfig.Fence.PartialRefreshTimeSeconds = 60;      //商品刷新时间s 感觉没什么用，还是看上面的UpdateTime
            traderConfig.Fence.PartialRefreshChangePercent = 80;    //商品内容刷新比例
            traderConfig.Fence.RegenerateAssortsOnRefresh = false;  //手动刷新时是否重置商品列表 但是开了后购买一件商品后也会全刷新
            traderConfig.Fence.WeaponDurabilityPercentMinMax = new ItemDurabilityCurrentMax() { Current = new() { Min = 50, Max = 100 }, Max = new() { Min = 100, Max = 100 } };//黑商武器耐久度预设 当前/最大耐久度
            traderConfig.Fence.ArmorMaxDurabilityPercentMinMax = new ItemDurabilityCurrentMax() { Current = new() { Min = 50, Max = 100 }, Max = new() { Min = 100, Max = 100 } };//黑商护甲耐久度预设 当前/最大耐久度
            traderConfig.Fence.CoopExtractGift.WeaponPresetCount = new MinMax<int>() { Min = 0, Max = 1 };  //合作撤离后黑商给的礼物 其中包含的武器数量
            //traderConfig.Fence.CoopExtractGift.ArmorPresetCount = new MinMax<int>() { Min = 0, Max = 0 };   //护甲数量 默认0/0，改了会报错
            traderConfig.Fence.CoopExtractGift.ItemCount = new MinMax<int>() { Min = 0, Max = 1 };          //其他物品数量

            traderConfig.Fence.Blacklist = [    //禁售商品名单
                //"5c164d2286f774194c5e69fa",     //Keycard 电子钥匙
                //"543be6674bdc2df1348b4569",     //食物和饮料
                "5448bf274bdc2dfc2f8b456a",     //安全箱
                //"5447bedf4bdc2d87278b4568",     //榴弹发射器
                //"6275303a9f372d6ea97f9ec7",     //M32A1 MSGL 40毫米榴弹发射器
                "62e9103049c018f425059f38",     //无线电发射器
                "59f32c3b86f77472a31742f0",     //USEC狗牌
                "6662e9f37fa79a6d83730fa0",     //USEC狗牌
                "6662ea05f6259762c56f3189",     //USEC狗牌
                "59f32bb586f774757e1e8442",     //BEAR狗牌
                "6662e9aca7e0b43baa3d5f74",     //BEAR狗牌
                "6662e9cda7e0b43baa3d5f76",     //BEAR狗牌
                //"627bce33f21bc425b06ab967",     //M32A1 40毫米弹巢
                "62f109593b54472778797866",     //RandomLootContainer 随机战利品容器
                "5d52cc5ba4b9367408500062",     //AGS 30x29毫米自动榴弹发射器
                "5d52d479a4b936793d58c76b",     //AGS-30 30榴弹箱 30x29
                "5e99711486f7744bfc4af328",     //Sanitar 急救包
                "62f10b79e7ee985f386b2f47",     //空投武器箱
                "633ffb5d419dbf4bea7004c6",     //空投武器箱
                "543be5dd4bdc2deb348b4569",     //钱
                "65649eb40bf0ed77b8044453",     //防具内置的护甲/插板
                "5448e54d4bdc2dcc718b4568",     //护甲
                "5a341c4086f77401f2541505",     //头盔 帽子
                "5422acb9af1c889c16000029",     //武器
                "64d0b40fbe2eed70e254e2d4",     //神圣护身符
                //"5fc22d7c187fea44d52eda44",     //Mk-18 .338 LM 精确射手步枪
                "646372518610c40fc20204e8",     //PK 7.62x54R 100发盒式弹匣
                "65ddcc9cfa85b9f17d0dfb07",     //无名者之声
                "660312cc4d6cdfa6f500c703",     //无名者臂带
                "6655e35b6bc645cb7b059912",     //“明眼”迫击炮袭告警装置
                //"6759673c76e93d8eb20b2080",     //海报
                //"676bf44c5539167c3603e869"      //RShG-2 72.5 毫米火箭发射器
                ];
            traderConfig.Fence.ItemTypeLimits.Values.ToList().ForEach(x => x += 10); //每种类别商品出售数量
            traderConfig.Fence.ItemCategoryRoublePriceLimit.Values.ToList().ForEach(x => x *= 100); //每种商品类别出售的总价值限制 数值越大卖的东西越好

            Globals.Configuration.FenceSettings.Levels.Values.ToList().ForEach(level => //黑商好感度等级
            {
                level.DeliveryGridSize = new XYZ { X = level.DeliveryGridSize.X * 2, Y = level.DeliveryGridSize.Y * 2 };  //BTR传送物品网格大小
                level.TransitGridSize = new XYZ { X = level.TransitGridSize.X * 2, Y = level.TransitGridSize.Y * 2 };      //旅行点传送物品网格大小
            });
            #endregion

            #endregion

            #region 维修套件
            var repairConfig = configServer.GetConfig<RepairConfig>();
            repairConfig.ApplyRandomizeDurabilityLoss = false;                  //修理物品时是否随机损失耐久度
            repairConfig.ArmorKitSkillPointGainPerRepairPointMultiplier = 1;    //护甲维修套件技能点增益（经验值）/每修复点乘数 默认0.05
            repairConfig.RepairKit.Armor.RarityWeight = new() { ["Common"] = 1, ["Rare"] = 20 };    //维修获得的增益的稀有度权重-常见/稀有 默认5:1
            repairConfig.RepairKit.Vest.RarityWeight = new() { ["Common"] = 1, ["Rare"] = 20 };
            repairConfig.RepairKit.Headwear.RarityWeight = new() { ["Common"] = 1, ["Rare"] = 20 };
            //repairConfig.RepairKit.Armor/Vest/Headwear.BonusTypeWeight = new() { ["DamageReduction"] = 1 }; //增益类型权重：降低收到的伤害

            repairConfig.RepairKit.Weapon.RarityWeight = new() { ["Common"] = 1, ["Rare"] = 20 };
            repairConfig.RepairKit.Weapon.BonusTypeWeight = new() { ["WeaponSpread"] = 10, ["MalfunctionProtections"] = 1 };    //增益类型权重： 默认1:1 降低武器散布/降低故障发生率
            repairConfig.RepairKit.Weapon.Rare["WeaponSpread"].ValuesMinMax = new() { Min = 0.6, Max = 0.7 };   //武器稀有增益的效果最大最小值 1-ValuesMinMax得到实际增益效果值
            repairConfig.RepairKit.Weapon.Rare["WeaponSpread"].ActiveDurabilityPercentMinMax = new() { Min = 20, Max = 30 };    //武器稀有增益的耐久最大最小值 100-ValuesMinMax得到实际增益效果值

            //Globals.Configuration.RepairSettings.MinimumLevelToApplyBuff = 1;    //维修套件出Buff的最低修理技能等级 默认10
            Globals.Configuration.SkillsSettings.LightVests.BuffSettings.CommonBuffMinChanceValue = 1;      //轻型护甲技能 普通增益Buff 基础概率值 默认0.15 x100=15%基础概率
            Globals.Configuration.SkillsSettings.HeavyVests.BuffSettings.CommonBuffMinChanceValue = 1;      //轻型护甲技能 普通增益Buff 基础概率值 默认0.15
            Globals.Configuration.SkillsSettings.WeaponTreatment.BuffSettings.CommonBuffMinChanceValue = 1; //武器维护技能 普通增益Buff 基础概率值 默认0.074
            Globals.Configuration.ArmorMaterials.Values.ToList().ForEach(armorType =>
            { //不同护甲材质维修时掉最大耐久的范围
                //armorType.Destructibility = 0;          //?材质损毁系数  有效护甲值为 = 护甲值÷材质损毁系数 如蜂窝煤甲(超高分子量聚乙烯)50耐久÷0.45=111耐久
                //armorType.ExplosionDestructibility = 0; //?或为手雷榴弹等爆炸物对护甲的材质损毁系数
                armorType.MaxRepairDegradation = 0;     //商人修-最大
                armorType.MaxRepairKitDegradation = 0;  //维修套件修-最大
                armorType.MinRepairDegradation = 0;
                armorType.MinRepairKitDegradation = 0;
            });
            #endregion

            #region Bot相关参数
            var pmcConfig = configServer.GetConfig<PmcConfig>();
            pmcConfig.WeaponHasEnhancementChancePercent = 50;       //PMC武器带增益的概率 默认5
            pmcConfig.LooseWeaponInBackpackChancePercent = 50;      //PMC背包内有完整武器的概率 默认15
            pmcConfig.IsUsec = 50;                                  //转换为USEC的概率 默认50
            pmcConfig.CustomPmcWaves.ToList().ForEach(x =>          //PMC波次刷新几率增加，时间减少
            {
                pmcConfig.CustomPmcWaves[x.Key].ForEach(y =>
                {
                    y.BossChance += 5;
                    y.Time *= 0.8;
                });
            });

            var botConfig = configServer.GetConfig<BotConfig>();
            botConfig.ShowTypeInNickname = true;                    //在昵称中显示Bot类型
            botConfig.MaxBotCap = new()     //地图同时存在的Bot最大数量
            {
                ["bigmap"] = 26,            //海关
                ["default"] = 18,           //
                ["factory4_day"] = 12,      //工厂（昼）
                ["factory4_night"] = 12,    //工厂（夜）
                ["interchange"] = 24,       //立交桥
                ["laboratory"] = 19,        //实验室
                ["lighthouse"] = 23,        //灯塔
                ["rezervbase"] = 23,        //储备站
                ["sandbox"] = 11,           //中心区
                ["sandbox_high"] = 12,      //中心区 高等级
                ["shoreline"] = 25,         //海岸线
                ["tarkovstreets"] = 24,     //街区
                ["woods"] = 23              //森林
            };
            #endregion

            #region 战局
            var inRaidConfig = configServer.GetConfig<InRaidConfig>();
            inRaidConfig.CarExtractBaseStandingGain = 0.5;      //黑车撤离增加黑商好感度
            inRaidConfig.CoopExtractBaseStandingGain = 0.5;     //合作撤离增加黑商好感度
            inRaidConfig.ScavExtractStandingGain = 0.5;         //SCAV模式撤离增加黑商好感度
            inRaidConfig.KeepFiRSecureContainerOnDeath = true;  //死亡后保持保险箱物品的带✓状态 貌似无效
            inRaidConfig.AlwaysKeepFoundInRaidOnRaidEnd = true; //战局结束时保持物品带✓  貌似无效

            var lostOnDeathConfig = configServer.GetConfig<LostOnDeathConfig>();   //死亡时装备的部位是否掉落
            //lostOnDeathConfig.Equipment.FirstPrimaryWeapon = false;   //如 头 甲 包 武器等
            lostOnDeathConfig.Equipment.Eyewear = false;        //眼部装备不掉落
            lostOnDeathConfig.QuestItems = false;               //死亡时保留任务物品
            #endregion
        }
        #endregion



        /*
        Profile.aki.receivedGifts = []; //删除已领取的礼物记录，可再次输入gift codes
        修改Scav血量
        */

    }

    #region Buff效果合集
    /// <summary> Buff效果合集 </summary>
    public class SuperBuffs
    {
        /*  Buff示例
        {
            "AbsoluteValue": true,      //是否以单位数值计算，改为false则以%百分比形式计算
            "BuffType": "SkillRate",    //buff类型，技能类(力量/耐力/活力 等)/效果类(生命/耐力恢复等)/解毒/移除失血
            "Chance": 1,                //buff生效概率（不是%，1就是100%，0.25就是25%）
            "Delay": 1,                 //延迟生效秒数（多少秒后生效）
            "Duration": 60,             //持续时间s
            "SkillName": "Endurance",   //技能名称
            "Value": 10                 //效果值（正数增加，负数减少，部分效果类如解毒为0）
        },
        */
        public static int Buff_Duration { get; set; } = 1800;   //持续时间

        #region 技能类（加等级）
        /// <summary>耐力</summary>
        public Buff Endurance = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Endurance", Value = 10 };

        /// <summary>力量</summary>
        public Buff Strength = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Strength", Value = 10 };

        /// <summary>活力</summary>
        public Buff Vitality = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Vitality", Value = 1 };

        /// <summary>健康</summary>
        public Buff Health = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Health", Value = 1 };

        /// <summary>抗压</summary>
        public Buff StressResistance = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "StressResistance", Value = 1 };

        /// <summary>代谢</summary>
        public Buff Metabolism = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Metabolism", Value = 1 };

        /// <summary>免疫</summary>
        public Buff Immunity = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Immunity", Value = 1 };

        /// <summary>感知</summary>
        public Buff Perception = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Perception", Value = 1 };

        /// <summary>智力</summary>
        public Buff Intellect = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Intellect", Value = 1 };

        /// <summary>专注</summary>
        public Buff Attention = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Attention", Value = 30 };

        /// <summary>魅力</summary>
        public Buff Charisma = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Charisma", Value = 1 };

        /// <summary>记忆</summary>
        public Buff Memory = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "Memory", Value = -1 };

        /// <summary>隐蔽行动</summary>
        public Buff CovertMovement = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "CovertMovement", Value = 0.1 };

        /// <summary>后坐力控制</summary>
        public Buff RecoilControl = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "RecoilControl", Value = 10 };

        /// <summary>弹匣训练</summary>
        public Buff MagDrills = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "MagDrills", Value = 1 };

        /// <summary>瞄准训练</summary>
        public Buff AimDrills = new Buff() { AbsoluteValue = true, BuffType = "SkillRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "AimDrills", Value = 1 };
        #endregion

        #region 正面效果类
        /// <summary>停住并预防失血</summary>
        public Buff RemoveAllBloodLosses = new Buff() { AbsoluteValue = false, BuffType = "RemoveAllBloodLosses", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 0 };

        /// <summary>受到伤害（头部除外）</summary>
        public Buff DamageModifier = new Buff() { AbsoluteValue = false, BuffType = "DamageModifier", Chance = 0.5, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = -0.1 };

        /// <summary>重量限制</summary>
        public Buff WeightLimit = new Buff() { AbsoluteValue = false, BuffType = "WeightLimit", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 0.1 };

        /// <summary>最大耐力</summary>
        public Buff MaxStamina = new Buff() { AbsoluteValue = true, BuffType = "MaxStamina", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 30 };

        /// <summary>耐力恢复</summary>
        public Buff StaminaRate = new Buff() { AbsoluteValue = true, BuffType = "StaminaRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 2 };

        /// <summary>生命恢复</summary>
        public Buff HealthRate = new Buff() { AbsoluteValue = true, BuffType = "HealthRate", Chance = 1, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 1 };

        /// <summary>能量恢复</summary>
        public Buff EnergyRate = new Buff() { AbsoluteValue = true, BuffType = "EnergyRate", Chance = 1, Delay = 60, Duration = Buff_Duration, SkillName = "", Value = -0.1 };

        /// <summary>水分恢复</summary>
        public Buff HydrationRate = new Buff() { AbsoluteValue = true, BuffType = "HydrationRate", Chance = 1, Delay = 60, Duration = Buff_Duration, SkillName = "", Value = -0.1 };
        #endregion

        #region 负面效果类
        /// <summary>疼痛</summary>
        public Buff Pain = new Buff() { AbsoluteValue = false, BuffType = "Pain", Chance = 0.25, Delay = 1, Duration = Buff_Duration * 0.5, SkillName = "", Value = 0 };

        /// <summary>挫伤</summary>
        public Buff Contusion = new Buff() { AbsoluteValue = false, BuffType = "Contusion", Chance = 0.5, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 1 };

        /// <summary>腹部出血</summary>
        public Buff StomachBloodloss = new Buff() { AbsoluteValue = false, BuffType = "StomachBloodloss", Chance = 0.25, Delay = 1, Duration = Buff_Duration, SkillName = "", Value = 0 };

        /// <summary>双手颤栗</summary>
        public Buff HandsTremor = new Buff() { AbsoluteValue = false, BuffType = "HandsTremor", Chance = 0.5, Delay = 0, Duration = 30, SkillName = "", Value = 0 };

        /// <summary>管视效应</summary>
        public Buff QuantumTunnelling = new Buff() { AbsoluteValue = false, BuffType = "QuantumTunnelling", Chance = 0.5, Delay = 0, Duration = 30, SkillName = "", Value = 0 };
        #endregion

        #region 其他
        /// <summary>体温</summary>
        public Buff BodyTemperature = new Buff() { AbsoluteValue = true, BuffType = "BodyTemperature", Chance = 1, Delay = 6, Duration = Buff_Duration, SkillName = "", Value = -7 };

        /// <summary>解毒剂</summary>
        public Buff Antidote = new Buff() { AbsoluteValue = true, BuffType = "Antidote", Chance = 1, Delay = 6, Duration = 60, SkillName = "", Value = 0 };
        #endregion

        /// <summary>
        /// 返回包含所有 Buff 的列表
        /// </summary>
        public List<Buff> AllBuffs => new List<Buff>()
        {
            Endurance, Strength, Vitality, Health, StressResistance, Metabolism, Immunity, Perception,Intellect, Attention, Charisma, Memory, CovertMovement, RecoilControl, MagDrills, AimDrills,
            RemoveAllBloodLosses, DamageModifier, WeightLimit, MaxStamina, StaminaRate, HealthRate, EnergyRate, HydrationRate,
            Pain, Contusion, StomachBloodloss, HandsTremor, QuantumTunnelling,
            BodyTemperature, Antidote
        };
    }
    #endregion


}
