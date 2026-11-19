using NetPress.Localization;

namespace NetPress.Blocks;

internal static partial class CoreBlocks
{
    private static readonly string[] PlaylistContext = ["showArtists", "showImages"];

    private static void AudioPlaylist(IBlockRegistry registry)
    {
        registry.AddCore("core/audio", b => b.Title(I18n.Mark("Audio.Title")).Description(I18n.Mark("Audio.Description"))
            .Category(BlockCategories.Media).Icon("audio").Keywords(I18n.Mark("Audio.Keywords"))
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("InserterLibrary.Media")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("Common.URL")))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.Boolean("autoplay", I18n.Mark("Common.Autoplay")))
            .Attribute(BlockAttributeDefinition.Boolean("loop", I18n.Mark("Common.Loop")))
            .Attribute(BlockAttributeDefinition.Enum("preload", ["none", "metadata", "auto"], I18n.Mark("VideoSettings.Preload")) with { Default = null })
            .TextAppearance()
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true, Padding = true, Margin = ["top", "bottom", "left", "right"] })
            .Content(BlockContent.None).RenderWith<AudioBlock>());
        registry.AddCore("core/playlist", b => b.Title(I18n.Mark("Playlist.Title")).Description(I18n.Mark("Playlist.Description"))
            .Category(BlockCategories.Media).Icon("audio").Keywords(I18n.Mark("Audio.Keywords"))
            .Attribute(BlockAttributeDefinition.Enum("type", ["audio"], defaultValue: "audio"))
            .Attribute(BlockAttributeDefinition.Enum("order", ["asc", "desc"], defaultValue: "asc"))
            .Attribute(BlockAttributeDefinition.Boolean("showTracklist", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showImages", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showPlayButtonArtwork"))
            .Attribute(BlockAttributeDefinition.Boolean("showArtists", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showNumbers", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showTrackLength", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("waveformStyle", ["bars", "mirror", "line", "blocks", "dots", "seekbar"], defaultValue: "bars"))
            .Attribute(BlockAttributeDefinition.Text("waveformColor", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("waveformGradient", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("waveformBackgroundColor", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("waveformBackgroundGradient", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true, BackgroundColor = true, TextColor = true, FontSize = true, Padding = true, Margin = ["top", "bottom", "left", "right"] })
            .ProvidesContext(PlaylistContext).Content(BlockContent.Blocks("core/playlist-track")).RendersChildren().RenderWith<PlaylistBlock>());
        registry.AddCore("core/playlist-track", b => b.Title(I18n.Mark("Playlist.TrackTitle")).Description(I18n.Mark("Playlist.TrackDescription"))
            .Category(BlockCategories.Media).Icon("audio").Parent("core/playlist").UsesContext(PlaylistContext)
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("InserterLibrary.Media")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("Common.URL")))
            .Attribute(BlockAttributeDefinition.Enum("type", ["audio"], defaultValue: "audio"))
            .Attribute(BlockAttributeDefinition.Text("title", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("artist", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("album", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Url("image"))
            .Attribute(BlockAttributeDefinition.Text("imageAlt", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("length", defaultValue: null, maxLength: 128))
            .Content(BlockContent.None).RenderWith<PlaylistTrackBlock>());
    }
}
