using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FactionFramework;

public sealed class ParcelMapLayer(ICoreAPI api, IWorldMapManager map) : TerritoryMapLayer(api, map, TerritoryMapKind.Parcels)
{
    internal const string Code = "ssff-parcels";
    public override string LayerGroupCode => Code;
    public override string Title => Lang.Get("maplayer-" + Code);
}

public sealed class InfluenceMapLayer(ICoreAPI api, IWorldMapManager map) : TerritoryMapLayer(api, map, TerritoryMapKind.Influence)
{
    internal const string Code = "ssff-influence";
    public override string LayerGroupCode => Code;
    public override string Title => Lang.Get("maplayer-" + Code);
}

public abstract class TerritoryMapLayer : MapLayer
{
    private readonly TerritoryMapKind kind;
    private readonly ICoreClientAPI? client;
    private readonly Dictionary<string, LoadedTexture> labels = new(StringComparer.Ordinal);
    private readonly Vec3d worldPosition = new();
    private readonly Vec2f viewPosition = new();
    private readonly List<(float X, float Y, float W, float H)> labelBoxes = [];
    private LoadedTexture? pixel;
    private TerritoryMapSnapshot? labelSnapshot;

    private protected TerritoryMapLayer(ICoreAPI api, IWorldMapManager map, TerritoryMapKind kind) : base(api, map)
    {
        this.kind = kind;
        client = api as ICoreClientAPI;
    }

    public override EnumMapAppSide DataSide => EnumMapAppSide.Client;
    public override bool RequireChunkLoaded => false;

    private static TerritoryMapRectangle View(GuiElementMap map)
        => new((int)Math.Floor(map.CurrentBlockViewBounds.X1), (int)Math.Floor(map.CurrentBlockViewBounds.Z1),
            (int)Math.Ceiling(map.CurrentBlockViewBounds.X2), (int)Math.Ceiling(map.CurrentBlockViewBounds.Z2));

    private bool IsFullMap => mapSink is WorldMapManager { worldMapDlg.DialogType: EnumDialogType.Dialog };

    private TerritoryMapClient? Reader => client?.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.TerritoryMap;

    private TerritoryMapSnapshot? Read(TerritoryMapClient reader, TerritoryMapRectangle view)
        => client?.World.Player?.Entity is { } player ? reader.Read(kind, player.Pos.Dimension, view) : null;

    public override void Render(GuiElementMap map, float dt)
    {
        if (!Active || Reader is not { } reader) return;
        var style = reader.Style(kind);
        if (!style.ShowBoundaries) return;

        var view = View(map);
        if (Read(reader, view) is not { } snapshot) return;
        bool full = IsFullMap;
        bool showNames = style.ShowNames(full);
        if (showNames && !ReferenceEquals(labelSnapshot, snapshot))
        {
            var names = snapshot.Areas.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string name in labels.Keys.Where(n => !names.Contains(n)).ToArray())
            {
                labels[name].Dispose();
                labels.Remove(name);
            }
            labelSnapshot = snapshot;
        }

        labelBoxes.Clear();
        int? customRgb = style.CustomRgb;
        float weight = style.LineWeight(RuntimeEnv.GUIScale);
        foreach (var area in snapshot.Areas)
        {
            var color = customRgb is int rgb ? (rgb >> 16, (rgb >> 8) & 255, rgb & 255) : Color(area.Id);
            var tint = new Vec4f(color.Item1 / 255f, color.Item2 / 255f, color.Item3 / 255f, style.FillOpacity / 100f);
            if (full && kind == TerritoryMapKind.Influence && style.FillOpacity > 0)
            {
                foreach (var part in area.Parts)
                    DrawArea(map, part.Clip(view), tint);
            }

            if (style.LineOpacity > 0)
            {
                tint.W = style.LineOpacity / 100f;
                foreach (var edge in area.Edges)
                    if (edge.Clip(view) is { } visible)
                        DrawEdge(map, visible, tint, weight);
            }

            if (showNames && labelBoxes.Count < 48) DrawLabel(map, area, view);
        }
    }

    private (int R, int G, int B) Color(string id)
    {
        if (kind == TerritoryMapKind.Parcels) return (255, 195, 94);
        int hash = 0;
        foreach (char c in id) hash = unchecked(hash * 31 + c);
        return ((uint)hash % 5) switch
        {
            0 => (120, 204, 255), 1 => (207, 155, 252), 2 => (125, 224, 181),
            3 => (244, 146, 171), _ => (135, 172, 255)
        };
    }

    private (float X, float Y) Screen(GuiElementMap map, double x, double z)
    {
        worldPosition.Set(x, 0, z);
        var pos = viewPosition;
        map.TranslateWorldPosToViewPos(worldPosition, ref pos);
        return ((float)map.Bounds.renderX + pos.X, (float)map.Bounds.renderY + pos.Y);
    }

    private void DrawEdge(GuiElementMap map, TerritoryMapEdge edge, Vec4f color, float weight)
    {
        var a = Screen(map, edge.X1, edge.Z1);
        var b = Screen(map, edge.X2, edge.Z2);
        Fill(Math.Min(a.X, b.X) - weight / 2, Math.Min(a.Y, b.Y) - weight / 2,
            Math.Abs(b.X - a.X) + weight, Math.Abs(b.Y - a.Y) + weight, kind == TerritoryMapKind.Parcels ? 55 : 54, color);
    }

    private void DrawArea(GuiElementMap map, TerritoryMapRectangle part, Vec4f color)
    {
        if (!part.HasArea) return;
        var a = Screen(map, part.MinX, part.MinZ);
        var b = Screen(map, part.MaxX, part.MaxZ);
        Fill(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y), 52, color);
    }

    private void Fill(float x, float y, float width, float height, float z, Vec4f color)
    {
        if (pixel == null)
        {
            using var surface = new ImageSurface(Format.Argb32, 1, 1);
            using var context = new Context(surface);
            context.SetSourceRGBA(1, 1, 1, 1);
            context.Paint();
            pixel = new LoadedTexture(client!, client!.Gui.LoadCairoTexture(surface, false), 1, 1);
        }
        client!.Render.Render2DTexture(pixel.TextureId, x, y, width, height, z, color);
    }

    private void DrawLabel(GuiElementMap map, TerritoryMapArea area, TerritoryMapRectangle view)
    {
        TerritoryMapRectangle part = default;
        foreach (var candidate in area.Parts)
        {
            var visible = candidate.Clip(view);
            if (visible.HasArea && visible.Area > part.Area) part = visible;
        }
        if (!part.HasArea) return;
        var a = Screen(map, part.MinX, part.MinZ);
        var b = Screen(map, part.MaxX, part.MaxZ);
        float width = Math.Abs(b.X - a.X), height = Math.Abs(b.Y - a.Y);
        if (height < 17 * RuntimeEnv.GUIScale || width < Math.Max(22, area.Name.Length * 5) * RuntimeEnv.GUIScale) return;
        if (!labels.TryGetValue(area.Name, out var texture))
        {
            if (labels.Count >= 96) return;
            texture = client!.Gui.TextTexture.GenTextTexture(area.Name, CairoFont.WhiteSmallText().WithStroke([0, 0, 0, 0.9], 2));
            labels.Add(area.Name, texture);
        }
        if (texture.Width > width || texture.Height > height) return;
        float x = (a.X + b.X - texture.Width) / 2, y = (a.Y + b.Y - texture.Height) / 2;
        float w = texture.Width + 4, h = texture.Height + 2;
        if (labelBoxes.Any(r => x < r.X + r.W && r.X < x + w && y < r.Y + r.H && r.Y < y + h)) return;
        labelBoxes.Add((x, y, w, h));
        client!.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, x, y, texture.Width, texture.Height, 57);
    }

    public override void OnMouseMoveClient(MouseEvent args, GuiElementMap map, StringBuilder hoverText)
    {
        if (!Active || !IsFullMap || Reader is not { } reader) return;
        var style = reader.Style(kind);
        if (!style.ShowBoundaries || Read(reader, View(map)) is not { } snapshot) return;
        var mouse = new Vec2f((float)(args.X - map.Bounds.renderX), (float)(args.Y - map.Bounds.renderY));
        var position = new Vec3d();
        map.TranslateViewPosToWorldPos(mouse, ref position);
        double fringe = Math.Max(3.0 * RuntimeEnv.GUIScale, style.LineWeight(RuntimeEnv.GUIScale) / 2)
            / Math.Max(.001, map.ZoomLevel);
        var names = snapshot.Areas.Where(a => a.Hits(position.X, position.Z, fringe))
            .Select(a => NativeChatText.Escape(a.Name)).Order(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
            hoverText.AppendLine($"{Title}: {name}");
        if (snapshot.Limited) hoverText.AppendLine(Lang.Get("schreissimplefactionframework:map-zoom-limit"));
    }

    public override void Dispose()
    {
        foreach (var texture in labels.Values) texture.Dispose();
        labels.Clear();
        pixel?.Dispose();
        pixel = null;
        base.Dispose();
    }
}
