using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace RukayaRace.Plants
{
    public class RukayaFigTreeExtension : DefModExtension
    {
        public float saplingGrowthThreshold = 0.5f;
        public string saplingGraphicPath;
        public string saplingLeaflessGraphicPath;
        public string saplingLeaflessSnowOverlayGraphicPath;
        public string leaflessGraphicPath;
        public string leaflessSnowOverlayGraphicPath;

        [Unsaved(false)] public Graphic SaplingGraphic;
        [Unsaved(false)] public Graphic SaplingLeaflessGraphic;
        [Unsaved(false)] public Graphic SaplingLeaflessSnowGraphic;
        [Unsaved(false)] public Graphic LeaflessGraphic;
        [Unsaved(false)] public Graphic LeaflessSnowGraphic;

        public override void ResolveReferences(Def parentDef)
        {
            base.ResolveReferences(parentDef);
            if (!(parentDef is ThingDef thingDef))
                return;

            LongEventHandler.ExecuteWhenFinished(() =>
            {
                GraphicData graphicData = thingDef.graphicData;
                SaplingGraphic = LoadGraphic(saplingGraphicPath, ShaderDatabase.CutoutPlant,
                    graphicData, graphicData.shaderParameters);
                SaplingLeaflessGraphic = LoadGraphic(saplingLeaflessGraphicPath,
                    ShaderDatabase.CutoutPlant, graphicData, null);
                SaplingLeaflessSnowGraphic = LoadGraphic(saplingLeaflessSnowOverlayGraphicPath,
                    ShaderDatabase.TransparentPlant, graphicData, null);
                LeaflessGraphic = LoadGraphic(leaflessGraphicPath,
                    ShaderDatabase.CutoutPlant, graphicData, null);
                LeaflessSnowGraphic = LoadGraphic(leaflessSnowOverlayGraphicPath,
                    ShaderDatabase.TransparentPlant, graphicData, null);
            });
        }

        private static Graphic LoadGraphic(string path, Shader shader, GraphicData data,
            System.Collections.Generic.List<ShaderParameter> shaderParameters)
        {
            if (path.NullOrEmpty())
                return null;
            return GraphicDatabase.Get(typeof(Graphic_Random), path, shader, data.drawSize,
                data.color, data.colorTwo, data, shaderParameters);
        }
    }

    public class Plant_RukayaFigTree : RimWorld.Plant
    {
        private static readonly Color32[] workingColors =
        {
            new Color32(255, 255, 255, 255),
            new Color32(255, 255, 255, 255),
            new Color32(255, 255, 255, 255),
            new Color32(255, 255, 255, 255)
        };

        private RukayaFigTreeExtension FigProps => def.GetModExtension<RukayaFigTreeExtension>();

        public override Graphic Graphic
        {
            get
            {
                if (LifeStage == RimWorld.PlantLifeStage.Sowing || FigProps == null
                    || (def.plant.pollutedGraphic != null && PositionHeld.IsPolluted(MapHeld)))
                    return base.Graphic;

                if (Growth < FigProps.saplingGrowthThreshold)
                    return LeaflessNow
                        ? FigProps.SaplingLeaflessGraphic
                        : FigProps.SaplingGraphic;

                if (LeaflessNow)
                    return FigProps.LeaflessGraphic;

                return HarvestableNow ? base.Graphic
                    : def.plant.immatureGraphic ?? base.Graphic;
            }
        }

        private Graphic SnowGraphic
        {
            get
            {
                if (FigProps == null || !LeaflessNow || Position.GetSnowDepth(Map) <= 0.8f)
                    return null;

                if (Growth < FigProps.saplingGrowthThreshold)
                    return FigProps.SaplingLeaflessSnowGraphic;

                return FigProps.LeaflessSnowGraphic;
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (Spawned)
                map.mapDrawer.MapMeshDirty(Position, MapMeshFlagDefOf.Things);
        }

        public override void TickLong()
        {
            float oldGrowth = Growth;
            bool oldSapling = FigProps != null && oldGrowth < FigProps.saplingGrowthThreshold;
            bool oldLeafless = LeaflessNow;
            bool oldHarvestable = HarvestableNow;
            base.TickLong();
            bool newSapling = FigProps != null && Growth < FigProps.saplingGrowthThreshold;
            if (Spawned && (oldSapling != newSapling || oldLeafless != LeaflessNow || oldHarvestable != HarvestableNow))
                Map.mapDrawer.MapMeshDirty(Position, MapMeshFlagDefOf.Things);
        }

        public override void PlantCollected(Pawn by, PlantDestructionMode plantDestructionMode)
        {
            float oldGrowth = Growth;
            base.PlantCollected(by, plantDestructionMode);
            if (Spawned && oldGrowth != Growth)
                Map.mapDrawer.MapMeshDirty(Position, MapMeshFlagDefOf.Things);
        }

        public override void Print(SectionLayer layer)
        {
            // Plant.Print's snow overlay property is non-virtual. Mirror its mesh pass here so
            // fruiting deciduous trees can use their leafless winter art and paired snow overlay.
            Vector3 center = this.TrueCenter();
            bool snowy = Position.GetSnowDepth(Map) > 0.8f;
            Graphic mainGraphic = Graphic;
            Graphic snowGraphic = SnowGraphic;
            Rand.PushState();
            Rand.Seed = Position.GetHashCode();
            int meshCount = Math.Max(1, Mathf.CeilToInt(Growth * def.plant.maxMeshCount));
            float sizeFactor = def.plant.visualSizeRange.LerpThroughRange(Growth);
            float plantSize = def.graphicData.drawSize.x * sizeFactor;
            int printed = 0;
            bool shiftedForCell = false;

            foreach (int index in PlantPosIndices.GetPositionIndices(this))
            {
                Vector3 position;
                if (def.plant.maxMeshCount == 1)
                {
                    position = center + Gen.RandomHorizontalVector(0.05f);
                    if (position.z - sizeFactor / 2f < Position.z)
                    {
                        position.z = Position.z + sizeFactor / 2f;
                        shiftedForCell = true;
                    }
                }
                else
                {
                    int gridWidth = Mathf.RoundToInt(Mathf.Sqrt(def.plant.maxMeshCount));
                    float cellSize = 1f / gridWidth;
                    position = Position.ToVector3();
                    position.y = def.Altitude;
                    position.x += 0.5f * cellSize + index / gridWidth * cellSize;
                    position.z += 0.5f * cellSize + index % gridWidth * cellSize;
                    position += Gen.RandomHorizontalVector(cellSize * 0.3f);
                }

                bool flipUv = Rand.Bool;
                Material mainMaterial = mainGraphic.MatSingleFor(this);
                Material snowMaterial = snowy && snowGraphic != null ? snowGraphic.MatSingleFor(this) : null;
                if (mainGraphic is Graphic_Random randomMain)
                {
                    int graphicIndex = Rand.Range(0, randomMain.SubGraphicsCount);
                    mainMaterial = randomMain.SubGraphicAtIndex(graphicIndex).MatSingle;
                    if (snowMaterial != null && snowGraphic is Graphic_Random randomSnow)
                        snowMaterial = randomSnow.SubGraphicAtIndex(graphicIndex % randomSnow.SubGraphicsCount).MatSingle;
                }

                Graphic.TryGetTextureAtlasReplacementInfo(mainMaterial, def.category.ToAtlasGroup(),
                    flipUv, false, out mainMaterial, out var uvs, out _);
                PlantUtility.SetWindExposureColors(workingColors, this);
                Vector2 drawSize = new Vector2(plantSize, plantSize);
                Printer_Plane.PrintPlane(layer, position, drawSize, mainMaterial, 0f, flipUv,
                    uvs, workingColors, 0.1f, this.HashOffset() % 1024);
                if (snowMaterial != null)
                {
                    Graphic.TryGetTextureAtlasReplacementInfo(snowMaterial, def.category.ToAtlasGroup(),
                        flipUv, false, out snowMaterial, out uvs, out _);
                    Printer_Plane.PrintPlane(layer, position.WithYOffset(0.0003658537f), drawSize,
                        snowMaterial, 0f, flipUv, uvs, workingColors, 0.1f, this.HashOffset() % 1024);
                }
                if (++printed >= meshCount)
                    break;
            }

            if (def.graphicData.shadowData != null)
            {
                Vector3 shadowCenter = center + def.graphicData.shadowData.offset * sizeFactor;
                if (shiftedForCell)
                    shadowCenter.z = Position.ToVector3Shifted().z + def.graphicData.shadowData.offset.z;
                shadowCenter.y -= 0.03658537f;
                Printer_Shadow.PrintShadow(layer, shadowCenter,
                    def.graphicData.shadowData.volume * sizeFactor, Rot4.North);
            }
            Rand.PopState();
        }
    }

}
