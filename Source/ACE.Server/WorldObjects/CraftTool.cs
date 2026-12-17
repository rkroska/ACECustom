using System;

using ACE.Entity;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers.ZoneControl;

namespace ACE.Server.WorldObjects
{
    public class CraftTool : Stackable
    {
        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public CraftTool(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public CraftTool(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
        }

        public override void HandleActionUseOnTarget(Player player, WorldObject target)
        {
            if (WeenieClassId == PetPotency.EssenceResidueWcid)
            {
                if (target is PetDevice essence)
                {
                    if (PetPotency.TrySpendResidueOnEssence(player, this, essence))
                    {
                        player.SendUseDoneEvent();
                        return;
                    }

                    player.SendUseDoneEvent();
                    return;
                }
            }

            if (WeenieClassId == PetPotency.EssenceResonatorWcid)
            {
                if (PetPotency.TrySalvageCapturedEssence(player, this, target))
                {
                    player.SendUseDoneEvent();
                    return;
                }

                player.SendUseDoneEvent();
                return;
            }

            if (PetDevice.IsEncapsulatedSpirit(this) && target is PetDevice petDevice)
            {
                petDevice.Refill(player, this);
                return;
            }

            if (GearEssences.IsGearEssence(WeenieClassId))
            {
                GearEssences.UseOnTarget(player, this, target);
                return;
            }

            if (Aetheria.IsAetheriaManaStone(this) && Aetheria.IsAetheria(target.WeenieClassId))
            {
                Aetheria.UseObjectOnTarget(player, this, target);
                return;
            }

            if (ZoneRareExchange.IsHammerOnRare(this, target))
            {
                ZoneRareExchange.HandleHammer(player, this, target);
                return;
            }

            // fallback on recipe manager
            base.HandleActionUseOnTarget(player, target);
        }

        public override void ActOnUse(WorldObject wo)
        {
            // Do nothing
        }
    }
}
