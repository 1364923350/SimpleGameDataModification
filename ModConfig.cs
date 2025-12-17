using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SimpleGameDataModification
{
    public class ModConfig
    {
        public bool Items_Enable { get; set; } = true;

        /// <summary>
        /// 背包容量修改开关
        /// </summary>
        public bool Items_Backpack_Enable { get; set; } = true;

        /// <summary>
        /// 弹匣容量倍数
        /// </summary>
        public int Items_Magazine_Multiplier { get; set; } = 1;

        /// <summary>
        /// 是否启用超级针剂
        /// </summary>
        public bool Items_Stimulator_Enable { get; set; } = true;

        /// <summary>
        /// 是否启用空间戒指
        /// </summary>
        public bool Items_Ring_Enable { get; set; } = true;

        /// <summary>
        /// 地图修改开关
        /// </summary>
        public bool Locations_Enable { get; set; } = true;

        /// <summary>
        /// 地图战局时长倍数
        /// </summary>
        public int Locations_EscapeTimeLimit_Multiplier { get; set; } = 4;

        /// <summary>
        /// 地图动态战利品（地面随机刷新的物品）倍率
        /// </summary>
        public double Locations_LooseLoot_Multiplier { get; set; } = 1;

        /// <summary>
        /// 地图静态战利品（固定容器内的物品）倍率
        /// </summary>
        public double Locations_StaticLoot_Multiplier { get; set; } = 1;

        /// <summary>
        /// 服务器参数修改开关
        /// </summary>
        public bool Config_Enable { get; set; } = true;

        /// <summary>
        /// 季节性活动修改开关
        /// </summary>
        public bool Config_SeasonalEvent_Enable { get; set; } = true;

        /// <summary>
        /// 全局技能成长速度
        /// </summary>
        public double Config_SkillProgressRate { get; set; } = 2;

        /// <summary>
        /// 可重复任务全部完成时刷新任务开关
        /// </summary>
        public bool RefreshRepeatableWhenAllSuccess_Enable { get; set; } = true;

        /// <summary>
        /// 藏身处修改开关
        /// </summary>
        public bool Hideout_Enable { get; set; } = true;

        /// <summary>
        /// PMC血量修改开关
        /// </summary>
        public bool Health_Enable { get; set; } = true;

        /// <summary>
        /// PMC身体血量倍数
        /// </summary>
        public double Health_Body_Multiplier { get; set; } = 10;

        /// <summary>
        /// PMC四肢血量倍数
        /// </summary>
        public double Health_Limbs_Multiplier { get; set; } = 5;

        /// <summary>
        /// 修复武器/护甲最大耐久值开关
        /// </summary>
        public bool Repair_Enable { get; set; } = true;

    }
}
