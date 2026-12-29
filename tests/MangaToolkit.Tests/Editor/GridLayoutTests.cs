using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

/// <summary>Layout numbers were taken from the original grid code (and compared on thousands of points).</summary>
public sealed class GridLayoutTests
{
    private static GridLayout Laid(int width = 1240, int height = 800, int cols = 8, int pages = 100)
    {
        var g = new GridLayout();
        g.Recalculate(width, height, cols, pages);
        return g;
    }

    [Fact]
    public void Card_sizes_follow_the_window_width()
    {
        var g = new GridLayout();
        var (maxScroll, pageStep) = g.Recalculate(1240, 800, 8, 100);

        Assert.Equal((8, 144, 8, 128, 181), (g.Cols, g.CardWidth, g.Inset, g.ThumbWidth, g.ThumbHeight));
        Assert.Equal((217, 227, 2969), (g.CardHeight, g.RowHeight, g.TotalHeight));      // 13 rows
        Assert.Equal((false, false), (g.ShowMeta, g.ShowEdit));                          // too narrow for the details and the edit button
        Assert.Equal((2169, 800), (maxScroll, pageStep));
    }

    [Fact]
    public void Wide_cards_show_details_and_the_edit_button_and_tiny_ones_shrink_their_inset()
    {
        var wide = Laid(cols: 4);
        Assert.Equal((true, true), (wide.ShowMeta, wide.ShowEdit));
        Assert.Equal(60, Laid(width: 300, cols: 16).CardWidth);                          // never narrower than 60
        Assert.Equal(5, Laid(width: 300, cols: 16).Inset);
        Assert.Equal(1, Laid(cols: 0).Cols);                                              // a bad column count becomes 1
    }

    [Fact]
    public void Cards_are_placed_row_by_row()
    {
        var g = Laid();
        Assert.Equal((8, 8), g.Pos(0));
        Assert.Equal((8 + 154, 8), g.Pos(1));
        Assert.Equal((8, 8 + 227), g.Pos(8));
        Assert.Equal((8 + 3 * 154, 8 + 2 * 227), g.Pos(19));
    }

    [Fact]
    public void Only_the_visible_rows_plus_one_of_slack_are_drawn()
    {
        var g = Laid();
        Assert.Equal((0, 40), g.VisibleRange(0, 800, 100));
        var (first, last) = g.VisibleRange(1000, 800, 100);
        Assert.Equal(24, first);
        Assert.Equal(72, last);
        Assert.Equal(100, g.VisibleRange(100000, 800, 100).Last);
    }

    [Fact]
    public void Scrolling_to_a_card_happens_only_when_it_is_off_screen()
    {
        var g = Laid();
        Assert.Null(g.ScrollToShow(3, 0, 800));
        Assert.Equal(g.Pos(40).Y - 8, g.ScrollToShow(40, 0, 800));
        Assert.Equal(0, g.ScrollToShow(0, 500, 800));
        Assert.Null(new GridLayout().ScrollToShow(0, 0, 800));                            // not laid out yet
    }

    [Theory]                                       // a card at (8, 8): thumbnail starts 8 px in, 128 x 181
    [InlineData(30, 30, 0, GridZone.Check)]        // top-left square
    [InlineData(8 + 8 + 128 - 20, 8 + 8 + 20, 0, GridZone.Delete)]   // top-right button
    [InlineData(80, 100, 0, GridZone.Thumb)]
    [InlineData(80, 8 + 8 + 181 + 8, 0, GridZone.Card)]            // the caption area below the thumbnail
    [InlineData(8 + 154 + 80, 100, 1, GridZone.Thumb)]
    public void A_point_is_a_card_and_a_part_of_it(double x, double y, int index, GridZone zone)
    {
        Assert.Equal((index, zone), Laid().Hit(x, y, 100));
    }

    [Fact]
    public void Nothing_is_hit_in_gaps_outside_the_grid_or_past_the_last_card()
    {
        var g = Laid();
        Assert.Null(g.Hit(2, 2, 100));                              // the padding
        Assert.Null(g.Hit(8 + 144 + 5, 100, 100));                  // the gap between two columns
        Assert.Null(g.Hit(50, 5000, 100));                          // below everything
        Assert.Null(g.Hit(8 + 154 * 3 + 50, 100, 3));               // a column with no page
        Assert.Null(new GridLayout().Hit(50, 50, 10));              // not laid out
    }

    [Fact]
    public void The_edit_button_exists_only_on_wide_cards()
    {
        var wide = Laid(cols: 4);                                   // 4 columns: edit button shown
        var thumbLeft = GridLayout.Pad + wide.Inset;
        var x = thumbLeft + wide.ThumbWidth - 2 * 6 - 30 - 10;      // inside the edit button
        Assert.Equal((0, GridZone.Edit), wide.Hit(x, GridLayout.Pad + wide.Inset + 10, 20));
        var narrow = Laid();
        var nx = GridLayout.Pad + narrow.Inset + narrow.ThumbWidth - 2 * 6 - 30 - 10;
        Assert.Equal((0, GridZone.Thumb), narrow.Hit(nx, GridLayout.Pad + narrow.Inset + 10, 100));
    }

    [Theory]
    [InlineData(0, 0, 0)]                          // before the first card
    [InlineData(100, 20, 1)]                       // past the middle of the first card: after it
    [InlineData(100, 300, 9)]                      // second row
    [InlineData(5000, 20, 8)]                      // far right: end of the first row
    [InlineData(5000, 99999, 100)]                 // far below and to the right: after the last page
    public void A_dragged_page_drops_between_cards(double x, double y, int expected)
    {
        Assert.Equal(expected, Laid().DropIndex(x, y, 100));
    }

    [Fact]
    public void The_drop_marker_sits_before_a_card_or_after_the_last_one()
    {
        var g = Laid(pages: 10);
        Assert.Equal((8 - 5, 8), g.DropMarker(0, 10));
        Assert.Equal((g.Pos(3).X - 5, g.Pos(3).Y), g.DropMarker(3, 10));
        var last = g.Pos(9);
        Assert.Equal((last.X + 144 + 5, last.Y), g.DropMarker(10, 10));
    }

    [Theory]
    [InlineData(10, 800, -30)]
    [InlineData(400, 800, 0)]
    [InlineData(790, 800, 30)]
    public void Dragging_near_an_edge_scrolls(double pointerY, int height, int delta)
    {
        Assert.Equal(delta, GridLayout.AutoscrollDelta(pointerY, height));
    }

    [Theory]
    [InlineData(GridZone.Check, false, false, 0, ClickAction.ToggleSelect)]
    [InlineData(GridZone.Delete, false, false, 0, ClickAction.Delete)]
    [InlineData(GridZone.Edit, true, false, 3, ClickAction.Edit)]
    [InlineData(GridZone.Thumb, true, false, 0, ClickAction.ToggleSelect)]
    [InlineData(GridZone.Thumb, false, true, 0, ClickAction.SelectRange)]
    [InlineData(GridZone.Thumb, false, false, 2, ClickAction.ToggleSelect)]     // while pages are selected a click selects more
    [InlineData(GridZone.Card, false, false, 0, ClickAction.Preview)]
    public void Clicking_a_card_part(GridZone zone, bool ctrl, bool shift, int selected, ClickAction expected)
    {
        Assert.Equal(expected, GridLayout.ClickActionFor(zone, ctrl, shift, selected));
    }

    [Theory]
    [InlineData(GridZone.Thumb, 4, 4, true)]
    [InlineData(GridZone.Thumb, 3, 4, false)]
    [InlineData(GridZone.Card, 8, 0, true)]
    [InlineData(GridZone.Thumb, 3, 3, false)]
    [InlineData(GridZone.Thumb, 7, 0, false)]
    [InlineData(GridZone.Check, 30, 30, false)]
    [InlineData(GridZone.Delete, 30, 30, false)]
    [InlineData(GridZone.Edit, 30, 30, false)]
    public void A_press_becomes_a_drag_after_eight_pixels_but_not_on_the_buttons(GridZone zone, double dx, double dy, bool expected)
    {
        Assert.Equal(expected, GridLayout.ShouldBeginDrag(zone, dx, dy));
    }

    [Fact]
    public void Dragging_a_selected_page_moves_the_whole_selection()
    {
        var pages = Enumerable.Range(0, 5).Select(i => new Page($"{i}.jpg", "/nonexistent")).ToList();
        pages[1].Selected = pages[3].Selected = true;

        Assert.Equal(new[] { pages[1], pages[3] }, GridLayout.DragPages(pages, pages[1], 2));
        Assert.Equal(new[] { pages[0] }, GridLayout.DragPages(pages, pages[0], 2));          // not part of the selection: only itself
        pages[3].Selected = false;
        Assert.Equal(new[] { pages[1] }, GridLayout.DragPages(pages, pages[1], 1));          // a lone selected page
    }

    [Theory]
    [InlineData("page_001.jpg", 200, "page_001.jpg")]
    [InlineData("a_rather_long_page_name.jpeg", 100, "a_rather…jpeg")]                // 7 px per letter, 9 px for the ellipsis
    [InlineData(".hiddenfile_with_a_long_name", 70, "…")]
    public void Long_names_are_shortened_keeping_the_extension(string name, double maxWidth, string expectedStart)
    {
        double Measure(string t) => t.Sum(c => c == '…' ? 9 : 7);
        var shown = GridLayout.ElideName(Measure, name, maxWidth);
        if (name.Length * 7 <= maxWidth) Assert.Equal(name, shown);
        else
        {
            Assert.True(Measure(shown) <= maxWidth || shown == "…" + Path.GetExtension(name), shown);
            Assert.Contains("…", shown);
            if (Path.GetExtension(name).Length > 0 && !name.StartsWith('.')) Assert.EndsWith(Path.GetExtension(name), shown);
        }
    }

    // ---- thumbnail cache

    [Fact]
    public void The_thumbnail_cache_forgets_the_least_recently_used_entries_when_full()
    {
        var cache = new ThumbCache<string>(maxBytes: 100);
        ThumbKey Key(int uid) => new(uid, 1.0, 100, 142);

        cache.Add(Key(1), "a", 40);
        cache.Add(Key(2), "b", 40);
        Assert.True(cache.TryGet(Key(1), out var a));                  // touching 1 makes 2 the oldest
        Assert.Equal("a", a);
        cache.Add(Key(3), "c", 40);                                    // 120 bytes: 2 goes

        Assert.False(cache.TryGet(Key(2), out _));
        Assert.True(cache.TryGet(Key(1), out _));
        Assert.True(cache.TryGet(Key(3), out _));
        Assert.Equal((2, 80L), (cache.Count, cache.Bytes));
    }

    [Fact]
    public void The_thumbnail_cache_keeps_a_single_entry_even_if_it_is_too_big_and_replaces_by_key()
    {
        var cache = new ThumbCache<string>(maxBytes: 10);
        var key = new ThumbKey(1, 5.0, 10, 10);
        cache.Add(key, "big", 50);
        Assert.Equal(1, cache.Count);

        cache.Add(key, "bigger", 60);
        Assert.Equal((1, 60L), (cache.Count, cache.Bytes));
        Assert.True(cache.TryGet(key, out var v));
        Assert.Equal("bigger", v);

        Assert.False(cache.TryGet(new ThumbKey(1, 6.0, 10, 10), out _));            // another modification time: another entry
        cache.Clear();
        Assert.Equal((0, 0L), (cache.Count, cache.Bytes));
    }
}
