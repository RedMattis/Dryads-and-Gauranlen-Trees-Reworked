using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Verse.Sound;
using Verse;
using System.Reflection;
using HarmonyLib;
using Verse.AI;
using Dryads;
using KTrie;

namespace Dryad
{
    

    public class CompProperties_NewTreeConnection : CompProperties_TreeConnection
    {
        public List<ThingDef> harmonyBuildings = [];
        public List<TreeTier> gauTiers = [];
        public CompProperties_NewTreeConnection()
        {
            compClass = typeof(CompNewTreeConnection);
        }
    }

    //public class GauLevel
    //{
    //    public int dryadCount = 0;
    //    public string info = "";
    //    //public string info_GauDist = "";

    //    public GauLevel(CompNewTreeConnection tree, List<(Thing thing, float distance)> nearbyThings, float mapHarmony, int totalShrineWealth, float localHarmony, float harmonyEfficiency, float mechanoidDisruption, float totalHarmony, float otherGauranlenDist)
    //    {
            
    //        dryadBuffLevel = tier.dryadHediffSeverity;
    //         pawnBuffLevel = tier.connectedHediffSeverity;

            
    //        dryadCount+=stoneCount;
    //        turretCount+=stoneCount*2;


    //    }
    //}

    [HarmonyPatch]
    [StaticConstructorOnStartup]
    public class CompNewTreeConnection : CompTreeConnection
    {
        public FieldInfo dryadsFI = null;
        public FieldInfo spawnTickFI = null;
        public FieldInfo leafEffecterFI = null;

        protected int actualMaxDryads = 1;
        protected int maxGreater = 0;

        private TreeTierTracker currentTier = null;

        public int turretSpawnTick = 0;
        public int animusStones = 0;
        public int TurretSpawnTickCooldown => (int)(15000 * Main.settings.turretSpawnTime);

        //protected List<Thing> turrets = new();
        protected List<Thing> plants = [];
        public CompProperties_NewTreeConnection NewProps => (CompProperties_NewTreeConnection)props;
        // "dryads" is private in the base class, so we need to use reflection to access it
        public List<Pawn> Dryads
        {
            get
            {
                if (dryadsFI == null)
                {
                    dryadsFI = typeof(CompTreeConnection).GetField("dryads", BindingFlags.NonPublic | BindingFlags.Instance);
                }
                return (List<Pawn>)dryadsFI.GetValue(this);
            }
        }
        public PawnKindDef GreaterDryadKind => DryadGreaterLink.GetGreaterVersionOf(desiredMode?.pawnKindDef)?.greaterDryad;
        public int SpawnTick
        {
            get
            {
                if (spawnTickFI == null)
                {
                    spawnTickFI = typeof(CompTreeConnection).GetField("spawnTick", BindingFlags.NonPublic | BindingFlags.Instance);
                }
                return (int)spawnTickFI.GetValue(this);
            }

        }
        public Effecter LeafEffecter
        {
            get
            {
                if (leafEffecterFI == null)
                {
                    leafEffecterFI = typeof(CompTreeConnection).GetField("leafEffecter", BindingFlags.NonPublic | BindingFlags.Instance);
                }
                return (Effecter)leafEffecterFI.GetValue(this);
            }
            set => leafEffecterFI.SetValue(this, value);
        }

        public TreeTierTracker CurrentTier
        {
            get
            {
                currentTier ??= GetGauLevel();
                return currentTier;
            }
            set => currentTier = value;
        }

        public void RemovePlant(Thing plant)
        {
            plants.Remove(plant);
        }
        public void AddPlant(Thing plant)
        {
            plants.Add(plant);
        }

        public bool CanSupportPlant(ThingDef plant, bool additional)
        {
            if (currentTier != null)
            {
                int currentCount = plants.Count(p => p.def == plant);
                int maxCount = currentTier.plants.FirstOrDefault(p => p.thingDef == plant).count;
                return additional ? currentCount < maxCount : currentCount <= maxCount;
            }
            return false;
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            var result = base.CompGetGizmosExtra();

            if (pruningGizmo is not Gizmo_FakePruningConfig)
            {
                pruningGizmo = new Gizmo_FakePruningConfig(this);
            }

            if (ConnectedPawn != null)
            {
                Command_Action severConnection = new()
                {
                    defaultLabel = "Dryad_SeverConnection".Translate(),
                    defaultDesc = "Dryad_SeverConnectionDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("Icons/Dryad_cut_connection", true),
                    action = DeleteConnection
                };
                result = result.Concat(new Gizmo[] { severConnection });
            }
            foreach (var gizmo in result)
            {
                yield return gizmo;
            }
        }

        public void DeleteConnection()
        {
            // Deselect so we don't get a stat request error.
            Find.Selector.Deselect(parent);

            SoundDefOf.GauranlenConnectionTorn.PlayOneShot(SoundInfo.InMap(parent));
            foreach (var dryad in Dryads)
            {
                ResetDryad(dryad);
                if (dryad.health.hediffSet.GetFirstHediffOfDef(CurrentTier.tier.dryadHediff) is Hediff dh)
                {
                    dryad.health.RemoveHediff(dh);
                }
            }
            var hediff = ConnectedPawn.health.hediffSet.GetFirstHediffOfDef(CurrentTier.tier.connectedPawnHediff);
            if (hediff != null)
            {
                ConnectedPawn.health.RemoveHediff(hediff);
            }

            connectedPawn = null;
            nextUntornTick = Find.TickManager.TicksGame + 60000;
        }

        public override void CompTick()
        {
            if (CurrentTier == null) RefreshConnection();
            if (Find.TickManager.TicksGame >= SpawnTick)
            {
                // Use reflection to run SpawnDryad();
                typeof(CompTreeConnection).GetMethod("SpawnDryad", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(this, null);
            }
            if (LeafEffecter == null)
            {
                LeafEffecter = EffecterDefOf.GauranlenLeavesBatch.Spawn();
                LeafEffecter.Trigger(parent, parent);
            }
            LeafEffecter?.EffectTick(parent, parent);
            if (!parent.IsHashIntervalTick(1000))
            {
                return;
            }
            if (Mode == GauranlenTreeModeDefOf.Gaumaker && Dryads.Count >= 3)
            {
                if (gaumakerPod == null && TryGetGaumakerCell(out var cell))
                {
                    gaumakerPod = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.GaumakerCocoon), cell, parent.Map);
                }
            }
            else if (gaumakerPod != null && !gaumakerPod.Destroyed)
            {
                gaumakerPod.Destroy();
                gaumakerPod = null;
            }
            RefreshConnection();
            RemoveDryadsOnWrongMap();

            if (HasProductionMode && Mode != desiredMode)
            {
                FinalizeMode();
            }
            TryUpgradeToGreaterDryad();
        }

        private void RemoveDryadsOnWrongMap()
        {
            List<Pawn> dryadsToRemove = [];
            foreach (var dryad in Dryads)
            {
                if (dryad.Map != parent.Map)
                {
                    Thing parentThing = dryad.ParentHolder switch
                    {
                        Thing directThing => directThing,
                        ThingComp thingComp => thingComp.parent,
                        Pawn_CarryTracker pawnCarryTracker => pawnCarryTracker.pawn,
                        _ => null,
                    };
                    if (parentThing == null || parentThing.Map != parent.Map)
                    {
                        dryadsToRemove.Add(dryad);
                        Log.Message($"Removing dryad {dryad?.Name} from tree {parent?.Label} because netiher it ({dryad?.Map}); nor its parent ({parentThing}, {parentThing?.Map}), if any; is on the same map as its tree {parent.Map}.\n" +
                            $"If the dryad was abandoned or teleported then this is normal.");
                    }
                }
            }
            for (int idx = dryadsToRemove.Count - 1; idx >= 0; idx--)
            {
                Pawn dryad = dryadsToRemove[idx];
                RemoveDryad(dryad);
            }
        }

        private void RefreshConnection()
        {
            var tierTracker = GetGauLevel();
            var tier = tierTracker.tier;
            actualMaxDryads = tierTracker.dryadCount;
            maxGreater = tierTracker.greaterDryadCount;

            if (actualMaxDryads > 4) ConnectionStrength = Mathf.Min(1, 0.90f + (actualMaxDryads - 4) * 0.01f);
            else if (actualMaxDryads == 4) ConnectionStrength = 0.90f;
            else if (actualMaxDryads == 3) ConnectionStrength = 0.75f;
            else if (actualMaxDryads == 2) ConnectionStrength = 0.5f;
            else if (actualMaxDryads == 1) ConnectionStrength = 0.25f;
            else if (actualMaxDryads == 0) ConnectionStrength = 0f;
            DesiredConnectionStrength = 0;

            // Fetch all dryads.
            foreach (var dryad in Dryads)
            {
                var dryadHediff = dryad.health.hediffSet.GetFirstHediffOfDef(tier.dryadHediff);
                if (dryadHediff == null)
                {
                    var hediff = dryad.health.AddHediff(tier.dryadHediff);
                    hediff.Severity = tier.dryadHediffSeverity;
                }
                else
                {
                    dryadHediff.Severity = tier.dryadHediffSeverity;
                }
            }

            if (ConnectedPawn != null)
            {
                var connectedPawnHediff = ConnectedPawn.health.hediffSet.GetFirstHediffOfDef(tier.connectedPawnHediff);
                if (connectedPawnHediff == null)
                {
                    connectedPawnHediff = ConnectedPawn.health.AddHediff(tier.connectedPawnHediff);
                    try
                    {
                        var dryadConnectionHediff = (DryadConnectionHediff)connectedPawnHediff;
                        dryadConnectionHediff.UpdateConnection(this, tier.connectedHediffSeverity);
                    }
                    catch { }
                }
                else
                {
                    var dryadConnectionHediff = (DryadConnectionHediff)connectedPawnHediff;
                    dryadConnectionHediff.UpdateConnection(this, tier.connectedHediffSeverity);
                }
            }
            SpawnPlants(tierTracker);
        }

        const int maxSpawnDist = 7;
        private void SpawnPlants(TreeTierTracker tierTracker)
        {
            plants.RemoveAll(t => t == null || t.Destroyed || !t.Spawned);

            if (turretSpawnTick > Find.TickManager.TicksGame) return;

            foreach(var (pToSpawn, plantDef) in tierTracker.plants.InRandomOrder())
            {
                int plantNumberSpawned = plants.Count(p => p.def == plantDef);
                if (plantNumberSpawned >= pToSpawn) continue;

                var plantRules = PlantSpawnRules.GetRulesForPlant(plantDef);
                if (plantRules == null)
                {
                    Log.Error($"PlantSpawnRules not found for {plantDef.defName}");
                    continue;
                }
                if (CellFinder.TryFindRandomCellNear(parent.Position, parent.Map, maxSpawnDist, (IntVec3 c)
                    => c.GetThingList(parent.Map).Any(t =>
                    // If not spawnOn is not defined check if the place is empty.
                    (plantRules.spawnOn == null && c.GetEdifice(parent.Map) == null) ||
                    // If spawnOn is defined check if the place is the right thing. And check is there is no in-progress construction there.
                    c.GetThingList(parent.Map).All(t => t?.def == plantRules.spawnOn) 
                    ), out var cell))
                {
                    bool neighValid = true;

                    // If the thing we are spawning is more than 1 tile, check if all the tiles are empty or filled with unimportant things.
                    if (plantDef.size.x > 1 || plantDef.size.z > 1)
                    {
                        neighValid = CheckValidBigPlantPlacement(plantDef, ref cell);
                    }
                    if (!neighValid) continue;

                    var plantThing = GenSpawn.Spawn(plantDef, cell, parent.Map);
                    plants.Add(plantThing);
                    plantThing.SetFaction(Faction.OfPlayer);
                    turretSpawnTick = Find.TickManager.TicksGame + Rand.Range(TurretSpawnTickCooldown/2, (int)(TurretSpawnTickCooldown*1.5f));

                    var plantComp = plantThing.TryGetComp<CompGauranlenConnection>();
                    if (plantComp != null)
                    {
                        plantComp.SetParentTree(parent);
                    }

                    return;
                }
            }

            // Shorter cooldown in case there was nothing to place, or it failed to place.
            turretSpawnTick = Find.TickManager.TicksGame + Rand.Range(TurretSpawnTickCooldown / 4, (int)(TurretSpawnTickCooldown));

            bool CheckValidBigPlantPlacement(ThingDef plantDef, ref IntVec3 cell)
            {
                IntVec2 size = plantDef.size;
                var possibleStartPositions = new List<IntVec3>();

                for (int x = -size.x + 1; x < size.x; x++)
                {
                    for (int z = -size.z + 1; z < size.z; z++)
                    {
                        possibleStartPositions.Add(new IntVec3(x, 0, z));
                    }
                }

                foreach (var startPos in possibleStartPositions)
                {
                    bool isValid = true;
                    for (int x = 0; x < size.x; x++)
                    {
                        for (int z = 0; z < size.z; z++)
                        {
                            IntVec3 c = cell + new IntVec3(x, 0, z) + startPos;

                            if (c == cell) continue;

                            // Check so it is inside the map.
                            if (!c.InBounds(parent.Map))
                            {
                                isValid = false;
                                break;
                            }
                            var allPants = tierTracker.plants.Select(p => p.thingDef).ToList();
                            var things = c.GetThingList(parent.Map);
                            if (!things.Empty() &&
                                !things.All(t => t.def.size.Area <= 1 &&
                                (allPants.Contains(t.def) || (t.def.IsPlant && !t.def.plant.IsTree))))
                            {
                                isValid = false;
                                break;
                            }
                        }
                        if (!isValid) break;
                    }

                    if (isValid)
                    {
                        cell += startPos;
                        return true;
                    }
                }
                return false;
            }
        }


        public override void PostDestroy(DestroyMode mode, Map previousMap)
        {
            foreach (var turret in plants.Where(t=>t != null && t.Destroyed == false))
            {
                turret.Destroy();
            }
            base.PostDestroy(mode, previousMap);
        }


        private (int time, TreeTierTracker) gaunLevelCached = (0, null);
        const int cacheTime = 500;
        private TreeTierTracker GetGauLevel()
        {
            if (gaunLevelCached.Item2 != null && Find.TickManager.TicksGame < gaunLevelCached.time + cacheTime)
            {
                return gaunLevelCached.Item2;
            }

            // Get all buildings withn range of the tree
            var otherGau = parent.Map.listerThings.ThingsInGroup(ThingRequestGroup.DryadSpawner);
            var allBuildings = parent.Map.listerBuildings.allBuildingsColonist;
            var nearBuildings = allBuildings.Where(b => b.Position.InHorDistOf(parent.Position, 10));
            var veryNearBuildings = allBuildings.Where(b => b.Position.InHorDistOf(parent.Position, 4));

            // Get the harmony from all buildings
            var hb = NewProps.harmonyBuildings;
            float localHarmony = nearBuildings.Where(b => hb.Contains(b.def)).Sum(HarmonyFromBuilding);
            float mapHarmony = allBuildings.Where(b => hb.Contains(b.def)).Sum(HarmonyFromBuilding);
            float harmonyDisruption = Main.settings.noHarmonyPenaltyFromBuildings ? 0 : GauranlenUtility.BuildingsAffectingConnectionStrengthAt(parent.Position, parent.Map, Props).Count;
            float mechanoidDisruption = parent.Map.mapPawns.AllPawns.Where(p => p.Faction == Faction.OfPlayer && p.RaceProps.IsMechanoid).Sum(p => (int)Mathf.Ceil(p.BodySize));
            mechanoidDisruption *= Main.settings.mechPenaltyScale;
            
            float totalHarmony = mapHarmony - mechanoidDisruption;
            // Mechs reduce map harmony. Nearby buildings determine local efficiency.

            float harmonyEfficiency = harmonyDisruption switch
            {
                <= 0 => 1,
                < 5 => 0.75f,
                < 10 => 0.60f,
                < 25 => 0.5f,
                < 50 => 0.4f,
                _ => 0.3f
            };

            // Check if another gauranlen tree is nearby
            var otherTrees = otherGau.Where(b => b.def == parent.def && b != parent);

            // Get the closest distance (if any other trees are around).
            float otherGauranlenDist = 99999;
            if (otherTrees.Any())
            {
                otherGauranlenDist = otherTrees.Min(b => b.Position.DistanceTo(parent.Position));
            }

            // Grab first 3 shrines, or less if there are less than 3
            float totalShrineWealth = nearBuildings.Where(b => hb.Contains(b.def)).OrderByDescending(b => b.MarketValue).Take(3).Sum(b => b.MarketValue);

            // Check if any of the buildings nearby is the AnimusStone
            int animaStoneCount = veryNearBuildings.Sum(b => b.def == ThingDefOf.AnimusStone ? 1 : 0);
            animusStones = animaStoneCount;

            totalShrineWealth *= (1 + animaStoneCount);

            const int gDistClose = 9;
            const int gDistMid = 14;
            localHarmony *= harmonyEfficiency;

            bool otherGauranlenClose = otherGauranlenDist < gDistClose;
            bool otherGauranlenMid = otherGauranlenDist < gDistMid;
            if (otherGauranlenClose)
            {
                localHarmony *= 0.75f;
            }
            else if (otherGauranlenMid)
            {
                localHarmony *= 0.9f;
            }
            string info = "";
            if (NewProps.gauTiers.Count == 0)
            {
                Log.Error("No tiers defined for " + parent.def.defName);
                return null;
            }
            // The final tier is the fallback even when map harmony is below its configured minimum.
            var tier = NewProps.gauTiers.FirstOrDefault(t => t.New_IsValidFor(this, localHarmony, totalHarmony, totalShrineWealth, otherGauranlenDist, animaStoneCount, ref info))
                ?? NewProps.gauTiers.Last();
            List<(Building thing, float distance)> thingsNearby = allBuildings.Select(b => (b, b.Position.DistanceTo(parent.Position))).ToList();

            var tracker = new TreeTierTracker(this, tier, thingsNearby, info);
            CurrentTier = tracker;

            gaunLevelCached = (Find.TickManager.TicksGame, tracker);
            return tracker;
        }

        public float HarmonyFromBuilding(Thing building)
        {
            bool isAnimaStone = building.def == ThingDefOf.AnimusStone;
            if (isAnimaStone)
            {
                return 5;
            }
            float focusPower = building.def.statBases.GetStatValueFromList(StatDefOf.MeditationFocusStrength, 0);
            int power = focusPower switch
            {
                > 0.29f => 2,
                _ => 1
            };
            // Check if building is made from Jade.
            if (building.Stuff == ThingDefOf.Jade && power <= 4)
            {
                power *= power > 1 ? 2 : 3;
            }
            return power;
        }

        private bool TryGetGaumakerCell(out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (CellFinder.TryFindRandomCellNear(parent.Position, parent.Map, 3, (IntVec3 c) => GauranlenUtility.CocoonAndPodCellValidator(c, parent.Map, ThingDefOf.Plant_PodGauranlen), out cell) || CellFinder.TryFindRandomCellNear(parent.Position, parent.Map, 3, (IntVec3 c) => GauranlenUtility.CocoonAndPodCellValidator(c, parent.Map, ThingDefOf.Plant_TreeGauranlen), out cell))
            {
                return true;
            }
            return false;
        }


        public override string CompInspectStringExtra()
        {
            StringBuilder text = new();
            string text2 = string.Empty;

            if (Dryads.Count < MaxDryads)
            {
                text2 = "SpawningDryadIn".Translate(NamedArgumentUtility.Named(Props.pawnKind, "DRYAD"), (SpawnTick - Find.TickManager.TicksGame).ToStringTicksToPeriod().Named("TIME")).Resolve();
            }

            if (!ConnectionTorn)
            {
                text.AppendLine("ConnectedPawn".Translate().Resolve() + ": " + (Connected ? ConnectedPawn.NameFullColored : "Nobody".Translate().CapitalizeFirst()));
            }
            else
            {
                text.AppendLine("ConnectionTorn".Translate(UntornInDurationTicks.ToStringTicksToPeriod()));
            }

            if (Connected)
            {
                if (Mode != null)
                {
                    text.AppendLine("GauranlenTreeMode".Translate() + ": " + Mode.LabelCap);
                }
                if (HasProductionMode && Mode != desiredMode)
                {
                    text.AppendLine("WaitingForConnectorToChangeCaste".Translate(ConnectedPawn.Named("CONNECTEDPAWN")));
                }
                if (!text2.NullOrEmpty())
                {
                    text.AppendLine(text2);
                }

                var tierTracker = GetGauLevel();
                text.AppendLine("Dryad_CurrentLevel".Translate(tierTracker.tier.label).Colorize(tierTracker.tier.tierColor));

                if (!tierTracker.info.NullOrEmpty())
                {
                    text.AppendLine(tierTracker.info);
                }

                if (MaxDryads > 0)
                {
                    text.Append("DryadPlural".Translate() + $" ({Dryads.Count}/{MaxDryads})");
                    if (Dryads.Count > 0)
                    {
                        text.Append(": " + Dryads.Select((Pawn x) => x.NameShortColored.Resolve()).ToCommaList().CapitalizeFirst());
                    }
                    text.AppendLine();
                }
                else
                {
                    text.AppendLine("Dryad_NotEnoughHarmony".Translate().Colorize(ColorLibrary.RedReadable));
                }
                if (animusStones>0)
                {
                    text.AppendLine("Dryad_AnimusStoneDirect".Translate(animusStones));
                }

                if (!HasProductionMode)
                {
                    text.AppendLine("AlertGauranlenTreeWithoutDryadTypeLabel".Translate().Colorize(ColorLibrary.RedReadable));
                }
                if (Mode == GauranlenTreeModeDefOf.Gaumaker && MaxDryads < 3)
                {
                    text.AppendLine("ConnectionStrengthTooWeakForGaumakerPod".Translate().Colorize(ColorLibrary.RedReadable));
                }
                if (plants.Count > 0)
                {
                    foreach ((int maxCount, ThingDef plant) in tierTracker.plants)
                    {
                        int currentPlantCount = plants.Count(p => p.def == plant);
                        text.AppendLine("Dryad_GauPlantNum".Translate(currentPlantCount, maxCount, plant.label));
                    }
                }
                string text3 = AffectingBuildingsDescription("Dryad_HarmonyAffectedBy");
                if (!text3.NullOrEmpty())
                {
                    text.AppendLine(text3);
                }
            }
            else if (!text2.NullOrEmpty())
            {
                text.AppendLine(text2);
            }
            return text.ToString().Trim();
        }
        
        public void TryUpgradeToGreaterDryad()
        {
            if (maxGreater == 0 || Dryads.NullOrEmpty())
            {
                return;
            }

            var baseKind = desiredMode.pawnKindDef;
            var nextTier = DryadGreaterLink.GetGreaterVersionOf(baseKind)?.greaterDryad;
            if (nextTier == null)
            {
                return;
            }
            int numGreater = Dryads.Count((Pawn x) => x.kindDef == nextTier);
            if (numGreater >= maxGreater)
            {
                return;
            }
            var regularDryads = Dryads.Where((Pawn x) => x.kindDef == baseKind).ToList();
            for (int idx = regularDryads.Count - 1; idx >= 0; idx--)
            {
                Pawn rDryad = regularDryads[idx];
                if (numGreater >= maxGreater)
                {
                    break;
                }
                if (rDryad.DestroyedOrNull())
                {
                    continue;
                }
                RemoveDryad(rDryad);
                rDryad.Destroy();
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(nextTier, null, PawnGenerationContext.NonPlayer, -1, forceGenerateNewPawn: false, allowDead: false, allowDowned: false, canGeneratePawnRelations: true, mustBeCapableOfViolence: false, 1f, forceAddFreeWarmLayerIfNeeded: false, allowGay: true, allowPregnant: false, allowFood: true, allowAddictions: true, inhabitant: false, certainlyBeenInCryptosleep: false, forceRedressWorldPawnIfFormerColonist: false, worldPawnFactionDoesntMatter: false, 0f, 0f, null, 1f, null, null, null, null, null, null, null, Gender.Male, null, null, null, null, forceNoIdeo: false, forceNoBackstory: false, forbidAnyTitle: false, forceDead: false, null, null, null, null, null, 0f, DevelopmentalStage.Newborn));
                typeof(CompTreeConnection).GetMethod("ResetDryad", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(this, [pawn]);
                pawn.connections?.ConnectTo(parent);
                Dryads.Add(pawn);
                
                // Spawn the new pawn
                GenSpawn.Spawn(pawn, parent.Position, parent.Map);
                EffecterDefOf.DryadEmergeFromCocoon.Spawn(pawn.Position, pawn.Map).Cleanup();
                numGreater++;
            }
        }

        [HarmonyPatch(typeof(CompTreeConnection), nameof(ShouldReturnToTree))]
        [HarmonyPostfix]
        public static void KeepSupportedGreaterDryads(CompTreeConnection __instance, Pawn dryad, ref bool __result)
        {
            if (__instance is not CompNewTreeConnection tree || tree.maxGreater <= 0
                || tree.Dryads.Count <= tree.MaxDryads || !tree.Dryads.Contains(dryad)
                || tree.GreaterDryadKind is not PawnKindDef greaterKind)
            {
                return;
            }

            // Vanilla sorts kinds other than the regular caste first. Keep the supported
            // Greater Dryads when the reserved slots force regular dryads back into the tree.
            var keepGreater = tree.Dryads.Where(pawn => pawn.kindDef == greaterKind)
                .OrderByDescending(pawn => pawn.ageTracker.AgeChronologicalTicks)
                .Take(Math.Min(tree.maxGreater, tree.MaxDryads)).ToList();
            if (keepGreater.Count == 0) return;
            __result = tree.Dryads.Where(pawn => !keepGreater.Contains(pawn))
                .OrderBy(pawn => pawn.kindDef == tree.DryadKind)
                .ThenBy(pawn => pawn.ageTracker.AgeChronologicalTicks)
                .Take(tree.Dryads.Count - tree.MaxDryads).Contains(dryad);
        }

        /// <summary>
        /// For compatibility with other mods that change the pruning gizmo, we replace it with a fake one that does nothing, so that other mods don't get null reference exceptions, etc.
        /// </summary>
        public class Gizmo_FakePruningConfig(CompTreeConnection connection) : Gizmo_PruningConfig(connection)
        {
            public override GizmoResult GizmoOnGUI(Vector2 topLeft, float maxWidth, GizmoRenderParms parms) =>
                new(GizmoState.Clear);
            public override float GetWidth(float maxWidth) => 0;
        }

        [HarmonyPatch(typeof(CompTreeConnection), "ResetDryad")]
        [HarmonyPostfix]
        public static void ResetDryadPostFix(CompTreeConnection __instance, Pawn dryad)
        {
            if (dryad == null && __instance?.ConnectedPawn != null) return;
            foreach (TrainableDef aDef in DefDatabase<TrainableDef>.AllDefs)
            {
                // Hax it so that dryads can be trained to rescue even if not combat trained.
                if (aDef.defName == "Rescue" &&
                    dryad?.def?.race?.trainableTags?.Contains("Help") == true)
                {
                    dryad.training.SetWantedRecursive(aDef, checkOn: true);
                    dryad.training.Train(aDef, __instance.ConnectedPawn, complete: true);
                }
            }
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref actualMaxDryads, "actualMaxDryads", 1);
            Scribe_Values.Look(ref maxGreater, "maxGreater", 0);
            Scribe_Values.Look(ref turretSpawnTick, "turretSpawnTick", 0);
            //Scribe_Deep.Look(ref currentTier, "currentTier");

            Scribe_Collections.Look(ref plants, "turrets", LookMode.Reference);
            //Scribe_Collections.Look(ref flowers, "flowers", LookMode.Reference);
            
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                // Remove all missing/destroyed turrets.
                plants.RemoveAll((Thing x) => x?.Destroyed ?? true);

                // Set the parent tree for all turrets.
                foreach (var plant in plants.Where(x=>x is ThingWithComps).Select(x=>(ThingWithComps)x))
                {
                    if (plant.GetComp<CompGauranlenConnection>() is CompGauranlenConnection gauCon)
                    {
                        gauCon.SetParentTree(parent);
                    }
                }
            }
        }
    }
}
