using Roadworks.Editing;
using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class EditingTests
{
    private static Document Cross()
    {
        var d = new Document();
        d.AddRoad([new(-50, 0), new(50, 0)], "urban_street", 2);
        d.AddRoad([new(0.5, -50), new(0.4, 1)], "residential_street", 2); // ends on the first road: a junction
        return d;
    }

    [Fact]
    public void A_road_drawn_onto_another_cuts_it_and_makes_a_junction()
    {
        var d = Cross();
        Assert.Equal((4, 3), (d.Recipe.Nodes.Count, d.Recipe.Roads.Count));
        var middle = d.Recipe.Nodes.Single(n => d.Recipe.Roads.Count(r => r.From == n.Id || r.To == n.Id) == 3);
        Assert.Equal(0, middle.At.Z, 6);
        var r = Roadbuilder.Build(d.Snapshot());
        Assert.Empty(ResultCheck.Check(r));
        Assert.Equal(Kind.Carriageway, r.Plan.At(new P2(0, -8)).Kind);
    }

    [Fact]
    public void Undo_and_redo_go_back_and_forth_exactly()
    {
        var d = new Document();
        var steps = new List<string> { RecipeFile.Write(d.Recipe) };
        void Note() => steps.Add(RecipeFile.Write(d.Recipe));
        d.AddRoad([new(0, 0), new(40, 0), new(60, 30)], "boulevard", 2); Note();
        d.AddArea([new(0, 20), new(30, 20), new(30, 40)], AreaKind.Square); Note();
        d.AddCrossing(new(20, 0)); Note();
        d.DeleteSelection(); Note();
        for (int i = steps.Count - 2; i >= 0; i--) { d.Undo(); Assert.Equal(steps[i], RecipeFile.Write(d.Recipe)); }
        Assert.False(d.CanUndo);
        for (int i = 1; i < steps.Count; i++) { d.Redo(); Assert.Equal(steps[i], RecipeFile.Write(d.Recipe)); }
        Assert.False(d.CanRedo);
    }

    [Fact]
    public void Dragging_is_one_step_and_can_be_given_up()
    {
        var d = Cross();
        string before = RecipeFile.Write(d.Recipe);
        d.Selection.Clear();
        d.Selection.Add(new(ItemKind.Node, d.Recipe.Nodes[0].Id));
        d.Begin();
        for (int i = 0; i < 30; i++) d.MoveSelection(new(0, 1));
        d.End();
        Assert.Equal(30, d.Recipe.Nodes[0].At.Z, 6);
        d.Undo();
        Assert.Equal(before, RecipeFile.Write(d.Recipe));
        d.Selection.Add(new(ItemKind.Node, d.Recipe.Nodes[0].Id));
        d.Begin(); d.MoveSelection(new(5, 5)); d.Cancel();
        Assert.Equal(before, RecipeFile.Write(d.Recipe));
    }

    [Fact]
    public void A_bad_road_changes_nothing()
    {
        var d = Cross();
        string before = RecipeFile.Write(d.Recipe);
        Assert.Throws<RecipeException>(() => d.AddRoad([new(80, 80), new(80.1, 80)], "urban_street", 2));
        Assert.Throws<RecipeException>(() => d.AddRoad([new(80, 80), new(120, 80)], "no_such_type", 2));
        Assert.Equal(before, RecipeFile.Write(d.Recipe));
    }

    [Fact]
    public void Deleting_a_node_between_two_like_roads_joins_them()
    {
        var d = new Document();
        d.AddRoad([new(0, 0), new(40, 0)], "urban_street", 2);
        d.AddRoad([new(90, 0), new(40, 0.5)], "urban_street", 2); // drawn the other way round
        d.Selection.Clear();
        d.Selection.Add(new(ItemKind.Node, d.Recipe.Nodes.Single(n => n.At.X == 40).Id));
        d.DeleteSelection();
        var road = Assert.Single(d.Recipe.Roads);
        Assert.Equal((0.0, 90.0), (Math.Min(d.Node(road.From)!.At.X, d.Node(road.To)!.At.X), Math.Max(d.Node(road.From)!.At.X, d.Node(road.To)!.At.X)));
    }

    [Fact]
    public void A_node_dropped_on_a_road_joins_it()
    {
        var d = Cross();
        d.AddRoad([new(-30, 40), new(-30, 20)], "residential_street", 2);
        d.Selection.Clear();
        d.Selection.Add(new(ItemKind.Node, d.Recipe.Nodes.Single(n => n.At == new P2(-30, 20)).Id));
        d.Begin(); d.MoveSelection(new(0, -19.2)); d.JoinDropped(2); d.End();
        Assert.Contains(d.Recipe.Nodes, n => d.Recipe.Roads.Count(r => r.From == n.Id || r.To == n.Id) == 3 && Math.Abs(n.At.X + 30) < 0.1);
        d.Undo();
        Assert.Contains(d.Recipe.Nodes, n => n.At == new P2(-30, 20));
    }

    [Fact]
    public void Picking_prefers_points_then_roads_then_areas()
    {
        var d = Cross();
        d.AddArea([new(-40, -30), new(40, -30), new(40, 30), new(-40, 30)], AreaKind.Square);
        d.Selection.Clear();
        Assert.Equal(ItemKind.Node, d.At(new(-50.5, 0.5), 2)!.Value.Kind);
        Assert.Equal(ItemKind.Road, d.At(new(-25, 3), 2)!.Value.Kind);
        Assert.Equal(ItemKind.Area, d.At(new(-25, 20), 2)!.Value.Kind);
        Assert.Null(d.At(new(70, 70), 2));
    }

    [Fact]
    public void Saving_and_opening_keeps_everything()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".recipe.json");
        try
        {
            var d = Cross();
            Assert.True(d.Unsaved);
            d.Save(path);
            Assert.False(d.Unsaved);
            Assert.Equal(RecipeFile.Write(d.Recipe), RecipeFile.Write(Document.Open(path).Recipe));
        }
        finally { File.Delete(path); }
    }
}
