namespace NetPress.Theming.Liquid;

/// <summary>
/// 核心区块的前台基础样式（38「所见即所得」的兜底）：多列、图集、按钮、表格、嵌入、视频、图片这几个
/// 「不写布局就看不出结构」的区块，主题没写样式时也得排得像样。只用渲染器实际输出的类选择器
/// （<c>.np-columns</c> / <c>.np-column</c> / <c>.np-gallery</c> / <c>.np-buttons</c> / <c>.np-button</c> /
/// <c>.np-table</c> / <c>.np-embed</c> / <c>.np-video</c> / <c>.np-image</c>），不碰元素默认样式，
/// 颜色一律走调色板令牌（<c>--np-color-*</c>）并带近黑 / 白兜底值，所以换风格变体不用改这里。
/// </summary>
/// <remarks>
/// 这是核心默认，排在全局样式表最前（<c>基础样式 → theme.json 三级规则 → 预设与对齐类</c>），
/// 主题的 <c>theme.json</c>、编辑器里选的颜色与间距、以及更靠后加载的主题样式表 <c>assets/main.css</c>
/// 都能覆盖它。编辑器画布的 <c>/_np/editor/styles.css</c> 把整串样式改写到 <c>.npe-canvas</c> 之下
/// （见 <see cref="CssScope"/>），所以这里的规则在画布里同样生效。
/// </remarks>
public static class BlockBaseCss
{
    private static string BorderDefaultsCss()
    {
        var css = ":where(.has-border-color){border-style:solid}\n";
        foreach (var side in new[] { "", "-top", "-right", "-bottom", "-left" })
        {
            foreach (var value in new[] { "color", "width" })
            {
                var property = "border" + side + "-" + value;
                css += ":where([style^=\"" + property + "\"],[style*=\";" + property + "\"],[style*=\"; " + property + "\"]){border" + side + "-style:solid}\n";
            }
        }
        return css;
    }

    private static string TableBorderCss()
    {
        var css = ".np-block-table .has-border-color>*,.np-block-table .has-border-color tr,.np-block-table .has-border-color th,.np-block-table .has-border-color td{border-color:inherit}\n";
        foreach (var property in new[] { "style", "width" })
        {
            var table = ".np-block-table table[style*=border-" + property + "]";
            css += table + ">*," + table + " tr," + table + " th," + table + " td{border-" + property + ":inherit" + (property == "width" ? ";border-style:inherit" : "") + "}\n";
        }
        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            var table = ".np-block-table table[style*=border-" + side + "-color]";
            var edge = "border-" + side + "-color";
            if (side is "top" or "bottom")
            {
                var row = side == "top" ? ":first-child" : ":last-child";
                css += table + ">*," + table + " tr" + row + "," + table + ">* th," + table + ">* td," + table + " tr" + row + " th," + table + " tr" + row + " td{" + edge + ":inherit}\n";
                css += table + " tr:not(" + row + "){" + edge + ":currentColor}\n";
            }
            else
            {
                var cell = side == "left" ? ":first-child" : ":last-child";
                css += table + ">*," + table + " tr," + table + " th," + table + " td" + cell + "{" + edge + ":inherit}\n";
            }
        }
        return css;
    }

    private static string SocialLinksCss()
    {
        using var stream = typeof(BlockBaseCss).Assembly.GetManifestResourceStream("NetPress.Theming.SocialLinks.css")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd() + "\n";
    }

    /// <summary>基础样式表（一行一条规则，与 <see cref="StyleCss.Presets"/> 的风格一致）。</summary>
    public static string Css { get; } = SocialLinksCss() + BorderDefaultsCss() + """
        .wp-block-social-links .screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        .wp-block-rss{box-sizing:border-box;list-style:none;padding:0}
        ul.wp-block-rss.alignleft{margin-right:2em}ul.wp-block-rss.alignright{margin-left:2em}
        ul.wp-block-rss.is-grid{display:flex;flex-wrap:wrap;padding:0}ul.wp-block-rss.is-grid li{margin:0 1em 1em 0;width:100%}
        @media(min-width:600px){ul.wp-block-rss.columns-2 li{width:calc(100% / 2 - 1em)}ul.wp-block-rss.columns-3 li{width:calc(100% / 3 - 1em)}ul.wp-block-rss.columns-4 li{width:calc(100% / 4 - 1em)}ul.wp-block-rss.columns-5 li{width:calc(100% / 5 - 1em)}ul.wp-block-rss.columns-6 li{width:calc(100% / 6 - 1em)}}
        .wp-block-rss__item-publish-date,.wp-block-rss__item-author{display:block;font-size:.8125em}
        .wp-block-comment-content,.wp-block-comment-date,.wp-block-comment-edit-link,.wp-block-comment-reply-link,.wp-block-post-comments{box-sizing:border-box}
        .comment-awaiting-moderation{display:block;font-size:.875em;line-height:1.5}
        .wp-block-comment-template{box-sizing:border-box;margin-bottom:0;max-width:100%;list-style:none;padding:0}
        .wp-block-comment-template li{clear:both}.wp-block-comment-template ol{margin-bottom:0;max-width:100%;list-style:none;padding-left:2rem}
        .wp-block-comment-template.alignleft{float:left}.wp-block-comment-template.alignright{float:right}.wp-block-comment-template.aligncenter{margin-left:auto;margin-right:auto;width:fit-content}
        .wp-block-comments-pagination>.wp-block-comments-pagination-next,.wp-block-comments-pagination>.wp-block-comments-pagination-previous,.wp-block-comments-pagination>.wp-block-comments-pagination-numbers{font-size:inherit}
        .wp-block-comments-pagination .wp-block-comments-pagination-previous-arrow{margin-right:1ch;display:inline-block}.wp-block-comments-pagination .wp-block-comments-pagination-next-arrow{margin-left:1ch;display:inline-block}
        .wp-block-comments-pagination.aligncenter{justify-content:center}
        :where(.wp-block-latest-comments){padding-left:0}ol.wp-block-latest-comments{margin-left:0;box-sizing:border-box}
        :where(.wp-block-latest-comments:not([style*=line-height] .wp-block-latest-comments__comment)){line-height:1.1}
        :where(.wp-block-latest-comments:not([style*=line-height] .wp-block-latest-comments__comment-excerpt p)){line-height:1.8}
        .has-dates :where(.wp-block-latest-comments:not([style*=line-height])),.has-excerpts :where(.wp-block-latest-comments:not([style*=line-height])){line-height:1.5}
        .wp-block-latest-comments__comment{list-style:none;margin-bottom:1em}.has-avatars .wp-block-latest-comments__comment{min-height:2.25em;list-style:none}
        .has-avatars .wp-block-latest-comments__comment .wp-block-latest-comments__comment-meta,.has-avatars .wp-block-latest-comments__comment .wp-block-latest-comments__comment-excerpt{margin-left:3.25em}
        .wp-block-latest-comments__comment-excerpt p{font-size:.875em;margin:.36em 0 1.4em}.wp-block-latest-comments__comment-date{display:block;font-size:.75em}
        .wp-block-latest-comments .avatar,.wp-block-latest-comments__comment-avatar{border-radius:1.5em;display:block;float:left;height:2.5em;margin-right:.75em;width:2.5em}
        .wp-block-latest-comments[style*=font-size] a,.wp-block-latest-comments[class*=-font-size] a{font-size:inherit}
        .np-block-math{overflow-x:auto;overflow-y:hidden}
        .np-block-icon{line-height:0}
        .np-block-icon.aligncenter{display:flex;justify-content:center}
        .np-block-icon svg{box-sizing:border-box;fill:currentColor}
        .np-block-icon svg.is-flip-horizontal{transform:scaleX(-1)}
        .np-block-icon svg.is-flip-vertical{transform:scaleY(-1)}
        .np-block-icon svg.is-flip-horizontal.is-flip-vertical{transform:scaleX(-1) scaleY(-1)}
        :where(.np-block-icon) svg{width:100%;height:100%}
        .wp-block-tab-list{gap:var(--np-finite-global-gap,var(--wp--style--block-gap,.5em))}
        .np-post-comments-form{box-sizing:border-box}
        :where(.np-post-comments-form textarea,.np-post-comments-form input:not([type=submit])){border:1px solid #949494;font-size:1em;font-family:inherit}
        :where(.np-post-comments-form textarea,.np-post-comments-form input:not([type=submit]):not([type=checkbox]):not([type=hidden])){padding:calc(.667em + 2px)}
        .np-post-comments-form .comment-form :is(textarea,input:not([type=submit]):not([type=checkbox]):not([type=hidden])){display:block;box-sizing:border-box;width:100%}
        .np-post-comments-form[style*=font-weight] :where(.comment-reply-title){font-weight:inherit}.np-post-comments-form[style*=font-style] :where(.comment-reply-title){font-style:inherit}
        .np-post-comments-form[style*=font-size] :where(.comment-reply-title),.np-post-comments-form[class*=-font-size] :where(.comment-reply-title){font-size:inherit}
        .np-post-comments-form[style*=line-height] :where(.comment-reply-title){line-height:inherit}.np-post-comments-form[style*=letter-spacing] :where(.comment-reply-title){letter-spacing:inherit}
        .np-post-comments-form .comment-reply-title{margin-bottom:0}.np-post-comments-form .comment-reply-title :where(small){font-size:smaller;margin-left:.5em}
        .np-post-comments-form :where(input[type=submit]){box-shadow:none;cursor:pointer;display:inline-block;text-align:center;overflow-wrap:break-word}
        .np-comment-logout-form{display:inline}.np-comment-logout{background:none;border:0;padding:0;font:inherit;color:inherit;text-decoration:underline;cursor:pointer}
        .comment-form-cookies-consent{display:flex;align-items:baseline;gap:.25em}.comment-form-cookies-consent input[type=checkbox]{flex:none;width:auto}
        .comment-respond .np-form-comment :is(textarea,input:not([type=submit]):not([type=checkbox]):not([type=hidden])){display:block;box-sizing:border-box;width:100%}
        .comment-respond :is(.comment-form-author,.comment-form-email,.comment-form-url) label{display:block;margin-bottom:.25em}
        .np-media-text{display:grid;grid-template-columns:50% auto;grid-template-rows:auto;box-sizing:border-box;direction:ltr}
        .np-media-text>.np-media-text__media{grid-column:1;grid-row:1;margin:0;min-width:0;align-self:center}.np-media-text>.np-media-text__content{grid-column:2;grid-row:1;min-width:0;padding:0 8%;align-self:center;word-break:break-word}
        .np-media-text.has-media-on-the-right>.np-media-text__media{grid-column:2}.np-media-text.has-media-on-the-right>.np-media-text__content{grid-column:1}
        .np-media-text>.np-media-text__media :is(img,video){display:block;width:100%;max-width:100%;height:auto;vertical-align:middle}.np-media-text>.np-media-text__media a{display:block}
        .np-media-text.is-vertically-aligned-top>:is(.np-media-text__media,.np-media-text__content){align-self:start}.np-media-text.is-vertically-aligned-bottom>:is(.np-media-text__media,.np-media-text__content){align-self:end}
        .np-media-text.is-image-fill-element>.np-media-text__media{position:relative;height:100%;min-height:250px}
        .np-media-text.is-image-fill-element>.np-media-text__media>a{height:100%}
        .np-media-text.is-image-fill-element>.np-media-text__media img{position:absolute;inset:0;width:100%;height:100%;object-fit:cover}
        @media(max-width:600px){.np-media-text.is-stacked-on-mobile{grid-template-columns:100%!important}.np-media-text.is-stacked-on-mobile>.np-media-text__media{grid-column:1;grid-row:1}.np-media-text.is-stacked-on-mobile>.np-media-text__content{grid-column:1;grid-row:2}}
        .np-cover{display:flex;align-items:center;justify-content:center;position:relative;isolation:isolate;min-height:430px;padding:1em;box-sizing:border-box;overflow:hidden}
        .np-cover.has-default-cover-font{--np-font-size-large:clamp(1.125rem,1.125rem + ((1vw - .2rem) * .392),1.375rem)}
        .np-site-title :where(a){color:inherit;font:inherit;letter-spacing:inherit;text-decoration:inherit}
        .np-block-spacer{clear:both}
        .np-site-logo{box-sizing:border-box;line-height:0}.np-site-logo a{display:inline-block;line-height:0}.np-site-logo img{height:auto;max-width:100%}.np-site-logo.is-default-size img{width:120px}.np-site-logo a,.np-site-logo img{border-radius:inherit}.np-site-logo.is-style-rounded{border-radius:9999px}.np-site-logo.aligncenter{text-align:center;margin-inline:auto}
        .np-site-logo--empty-preview,.np-site-tagline__preview-placeholder,.np-navigation__preview-trigger{display:none}
        :where(:root){--np-font-size-small:.875rem;--np-font-size-medium:clamp(1rem,1rem + ((1vw - .2rem) * .196),1.125rem);--np-font-size-large:clamp(1.125rem,1.125rem + ((1vw - .2rem) * .392),1.375rem);--np-font-size-x-large:clamp(1.75rem,1.75rem + ((1vw - .2rem) * .392),2rem);--np-font-size-xx-large:clamp(2.15rem,2.15rem + ((1vw - .2rem) * 1.333),3rem)}
        .np-group{box-sizing:border-box}:where(.np-group){border:0 solid}
        .np-cover.is-dark:where(:not(.has-text-color)){color:#fff}.np-cover.is-light:where(:not(.has-text-color)){color:#000}
        .np-cover>.np-cover__media,.np-cover>.np-cover__overlay{position:absolute;inset:0;width:100%;height:100%;max-width:none;max-height:none;margin:0;pointer-events:none}
        .np-cover>.np-cover__media{object-fit:cover;z-index:0}
        .np-cover__media--fixed{background-attachment:fixed}
        @supports (-webkit-touch-callout:inherit){.np-cover__media--fixed{background-attachment:scroll}}
        @media (prefers-reduced-motion:reduce){.np-cover__media--fixed{background-attachment:scroll}}
        .np-cover>.np-cover__embed{inset:50% auto auto 50%;width:100vw;height:100vh;min-width:100%;min-height:100%;transform:translate(-50%,-50%);border:0}
        .np-cover>.np-cover__overlay{background:#000;z-index:1}
        .np-cover>.np-cover__inner{width:100%;z-index:2;position:relative;color:inherit}
        .np-cover.has-position-top-left,.np-cover.has-position-top-center,.np-cover.has-position-top-right{align-items:flex-start}
        .np-cover.has-position-bottom-left,.np-cover.has-position-bottom-center,.np-cover.has-position-bottom-right{align-items:flex-end}
        .np-cover.has-position-top-left,.np-cover.has-position-center-left,.np-cover.has-position-bottom-left{justify-content:flex-start}
        .np-cover.has-position-top-right,.np-cover.has-position-center-right,.np-cover.has-position-bottom-right{justify-content:flex-end}
        .np-cover:not(.has-position-center-center)>.np-cover__inner{width:auto}
        :where(.np-block-quote){--np-child-block-gap:20px;background-size:cover;border:0 solid currentColor;border-left-width:2px;padding:20px 30px;font-size:var(--np-font-size-large,1.33rem);font-weight:300}
        .np-block-quote.is-style-plain{border:0 none transparent;padding:0}
        :where(.np-block-quote)>:first-child{margin-block:0}
        :where(.np-block-quote)>:not(:first-child){margin-block:var(--np-child-block-gap) 0}
        :where(.np-block-quote)>cite{display:block;font-size:14px;font-style:normal;line-height:1.4}
        :where(.np-block-pullquote){box-sizing:border-box;margin:0 0 1em;padding:4em 0;text-align:center;overflow-wrap:break-word;font-size:1.5em;line-height:1.6;background-size:cover}
        :where(.np-block-pullquote)>blockquote{margin:0;color:inherit}
        :where(.np-block-pullquote)>blockquote>p{margin-top:0;color:inherit}
        :where(.np-block-pullquote)>blockquote>p:last-child{margin-bottom:0}
        :where(.np-block-pullquote)>blockquote>cite{position:relative;display:block;font-size:.8125em}
        :where(.np-block-pullquote).alignleft,:where(.np-block-pullquote).alignright{max-width:420px}
        :where(.np-block-pullquote).is-style-solid-color{border:none}
        :where(.np-block-pullquote).is-style-solid-color>blockquote{margin-inline:auto;max-width:60%}
        :where(.np-block-pullquote).is-style-solid-color>blockquote>p{margin-block:0;font-size:2em}
        :where(.np-block-pullquote).is-style-solid-color>blockquote>cite{text-transform:none;font-style:normal}
        :where(.np-block-preformatted){white-space:pre-wrap;overflow-wrap:break-word}
        :where(.np-block-preformatted.has-background){padding:1.25em 2.375em}
        :where(pre.np-block-verse){box-sizing:border-box;overflow:auto;white-space:pre-wrap;min-width:1em;word-break:break-word;font-family:inherit;background-size:cover}
        :where(.np-block-read-more){display:block;width:fit-content;text-decoration:none}
        :where(.np-block-categories){box-sizing:border-box}
        .np-block-tag-cloud{box-sizing:border-box}
        .np-block-tag-cloud.aligncenter{text-align:center;justify-content:center}
        .np-block-tag-cloud a{display:inline-block;margin-right:5px}
        .np-block-tag-cloud span{display:inline-block;margin-left:5px;text-decoration:none}
        :root :where(.np-block-tag-cloud.is-style-outline){display:flex;flex-wrap:wrap;gap:1ch}
        :root :where(.np-block-tag-cloud.is-style-outline a){border:1px solid currentColor;font-size:unset!important;margin-right:0;padding:1ch 2ch;text-decoration:none!important}
        :where(.np-term-name,.np-term-count,.np-term-description){box-sizing:border-box}
        :where(.np-term-description){margin-block:var(--np-style-block-gap,1.25em)}
        .np-term-description p{margin-block:0}
        :where(.np-term-template){box-sizing:border-box;margin-block:0;max-width:100%;list-style:none;padding:0}
        .np-post-terms{box-sizing:border-box}
        .np-block-loginout{box-sizing:border-box}
        .np-block-search{box-sizing:border-box}
        .np-block-search .wp-block-search__label{display:block;width:100%;font-weight:700}
        .np-block-search .wp-block-search__label.screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        .np-block-search .wp-block-search__inside-wrapper{display:flex;flex:auto;flex-wrap:nowrap;max-width:100%}
        .np-block-search .wp-block-search__input{box-sizing:border-box;flex-grow:1;min-width:3rem;width:auto;margin:0;padding:8px;border:1px solid #949494;font:inherit;letter-spacing:inherit;text-transform:inherit;text-decoration:none!important;appearance:auto}
        .np-block-search .wp-block-search__button{box-sizing:border-box;flex-shrink:0;margin-inline-start:10px;padding:6px 10px;border:1px solid #ccc;font:inherit;word-break:normal;cursor:pointer}
        .np-block-search .wp-block-search__button.has-icon{line-height:0}
        .np-block-search .wp-block-search__button svg{fill:currentColor;vertical-align:text-bottom;min-width:24px;min-height:24px;width:1.25em;height:1.25em}
        .np-block-search.wp-block-search__button-inside .wp-block-search__inside-wrapper{box-sizing:border-box;padding:4px;border:1px solid #949494;background:#fff}
        .np-block-search.wp-block-search__button-inside .wp-block-search__input{border:none;border-radius:0;padding:0 4px}
        .np-block-search.wp-block-search__button-inside .wp-block-search__input:focus{outline:none}
        .np-block-search.wp-block-search__button-inside .wp-block-search__button{padding:4px 8px}
        .np-block-search.wp-block-search__button-only .wp-block-search__button{display:flex;justify-content:center;margin-inline-start:0;max-width:100%}
        .np-block-search.wp-block-search__button-only .wp-block-search__inside-wrapper{min-width:0!important;transition-property:width}
        .np-block-search.wp-block-search__button-only .wp-block-search__input{transition-duration:300ms;flex-basis:100%}
        .np-block-search.wp-block-search__searchfield-hidden,.np-block-search.wp-block-search__searchfield-hidden .wp-block-search__inside-wrapper{overflow:hidden}
        .np-block-search.wp-block-search__searchfield-hidden .wp-block-search__input{width:0!important;min-width:0!important;padding-inline:0!important;border-inline-width:0!important;flex-grow:0;flex-basis:0;margin:0}
        .np-block-search.aligncenter .wp-block-search__inside-wrapper{margin-inline:auto}
        .np-block-search.alignright .wp-block-search__inside-wrapper{margin-inline-start:auto}
        .np-block-archives{box-sizing:border-box}
        .np-block-archives-dropdown label{display:block}
        .np-block-archives-dropdown select{max-width:100%}
        .np-block-archives .screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        .np-block-calendar{text-align:center}
        .np-block-breadcrumbs{box-sizing:border-box}
        .np-block-breadcrumbs ol{list-style:none;margin:0;padding:0;display:flex;flex-wrap:wrap;align-items:center}
        .np-block-breadcrumbs li{margin:0;padding:0;display:flex;align-items:center}
        .np-block-breadcrumbs li:not(:last-child)::after{content:var(--separator,"/") / "";margin:0 .5em;opacity:.7}
        .np-block-breadcrumbs span{color:inherit}
        .np-block-calendar table{width:100%;border-collapse:collapse}
        .np-block-calendar :is(td,th){padding:.25em;border:1px solid}
        .np-block-calendar th{font-weight:400}
        .np-block-calendar caption{background-color:inherit}
        .np-block-calendar table:where(:not(.has-text-color)){color:#40464d}
        .np-block-calendar table:where(:not(.has-text-color)) :is(td,th){border-color:#ddd}
        .np-block-calendar table:where(:not(.has-background)) th{background:#ddd}
        .np-block-calendar .has-background th{background:inherit}
        .np-block-calendar .has-text-color th{color:inherit}
        .np-block-avatar{box-sizing:border-box;line-height:0}
        .np-block-avatar img{box-sizing:border-box;object-fit:cover}
        .np-block-avatar.aligncenter{text-align:center}
        :where(.is-layout-flow,.is-layout-constrained,.npe-doc)>.np-block-avatar:where(.alignleft){margin-inline-start:0;margin-inline-end:2em;margin-block-end:0}
        :where(.is-layout-flow,.is-layout-constrained,.npe-doc)>.np-block-avatar:where(.alignright){margin-inline-start:2em;margin-inline-end:0;margin-block-end:0}
        .np-loginout-logout{display:inline;margin:0}
        .np-block-loginout .np-loginout-link{background:none;border:0;color:var(--np-loginout-link-color,inherit);cursor:pointer;font:inherit;padding:0;text-decoration:underline}
        .np-block-loginout .np-loginout-link:hover{color:var(--np-loginout-link-hover,var(--np-loginout-link-color,inherit))}
        .np-loginout-form .login-username label,.np-loginout-form .login-password label{display:block}
        .np-post-terms .np-post-terms__separator{white-space:pre-wrap}
        .np-block-post-navigation-link__arrow-previous{display:inline-block;margin-inline-end:1ch}
        .np-block-post-navigation-link__arrow-next{display:inline-block;margin-inline-start:1ch}
        .np-block-post-navigation-link:dir(rtl) [class*=np-block-post-navigation-link__arrow-]:not(.is-arrow-chevron){transform:scaleX(-1)}
        :where(.np-block-latest-posts){box-sizing:border-box;list-style:none;padding-left:0}
        :where(.np-block-latest-posts)>li{clear:both;overflow-wrap:break-word}
        :where(.np-block-latest-posts.alignleft){margin-right:2em}
        :where(.np-block-latest-posts.alignright){margin-left:2em}
        .np-block-latest-posts__post-date,.np-block-latest-posts__post-author{display:block;font-size:.8125em}
        .np-block-latest-posts__post-excerpt,.np-block-latest-posts__post-full-content{margin-top:.5em;margin-bottom:1em}
        .np-block-latest-posts__featured-image a{display:inline-block}
        .np-block-latest-posts__featured-image img{height:auto;width:auto;max-width:100%}
        .np-block-latest-posts__featured-image.alignleft{margin-right:1em;float:left}
        .np-block-latest-posts__featured-image.alignright{margin-left:1em;float:right}
        .np-block-latest-posts__featured-image.aligncenter{margin-bottom:1em;text-align:center}
        .np-block-latest-posts .screen-reader-text{border:0;clip:rect(1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        @media(max-width:600px){.np-block-latest-posts.is-layout-grid:not(.has-native-responsive-grid){grid-template-columns:1fr}}
        :where(.np-block-categories-dropdown) .np-block-categories__label{display:block}
        :where(.np-block-categories-list) .children{padding-inline-start:2.5em}
        .np-block-categories-dropdown .screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        .np-block-read-more .screen-reader-text,.np-post-comments-link .screen-reader-text,.np-image-lightbox .screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        :where(.is-layout-flow,.is-layout-constrained)>*{--np-flow-first-child-margin:initial;--np-flow-last-child-margin:initial;--np-parent-flow-margin-start:initial;--np-parent-flow-margin-end:initial;margin-block-start:var(--np-parent-block-gap,var(--np-style-block-gap,1.2rem));margin-block-end:0}
        :where(.is-layout-flow,.is-layout-constrained)>:first-child{--np-flow-first-child-margin:0px;margin-block-start:0}
        :where(.is-layout-flow,.is-layout-constrained)>:last-child{--np-flow-last-child-margin:0px;margin-block-end:0}
        :is(.is-layout-flex,.is-layout-grid) > :where(*){margin:0}
        .is-layout-constrained>:where(:not(.alignleft):not(.alignright):not(.alignfull)){max-width:var(--np-parent-content,var(--np-layout-content,none));margin-left:var(--np-parent-margin-left,auto)!important;margin-right:var(--np-parent-margin-right,auto)!important}
        .is-layout-constrained>.alignwide{max-width:var(--np-parent-wide,var(--np-layout-wide,none))}
        .is-layout-constrained>.alignfull{width:auto;max-width:none;margin-left:calc(var(--np-parent-padding-left,0px)*-1)!important;margin-right:calc(var(--np-parent-padding-right,0px)*-1)!important}
        .np-columns{display:flex;flex-wrap:wrap;gap:2em;box-sizing:border-box}
        :where(.np-columns.has-background){padding:1.25em 2.375em}
        .np-column{flex:1 1 0;min-width:0;box-sizing:border-box}
        .np-column[style*="flex-basis"]{flex-grow:0}
        .np-columns.is-vertically-aligned-center{align-items:center}
        .np-columns.is-vertically-aligned-bottom{align-items:flex-end}
        .np-column.is-vertically-aligned-top{align-self:flex-start}
        .np-column.is-vertically-aligned-center{align-self:center}
        .np-column.is-vertically-aligned-bottom{align-self:flex-end}
        .np-column.is-vertically-aligned-stretch{align-self:stretch}
        .np-columns.is-not-stacked-on-mobile{flex-wrap:nowrap}
        @media (min-width:782px){
        .np-columns{flex-wrap:nowrap}
        }
        @media (max-width:781px){
        .np-columns:not(.is-not-stacked-on-mobile)>.np-column{flex-basis:100%!important}
        }
        .np-gallery{display:grid;gap:var(--np-gallery-gap-default,var(--np-style-block-gap,.5em));grid-template-columns:repeat(3,minmax(0,1fr));margin:0}
        .np-gallery[data-columns="1"]{grid-template-columns:repeat(1,minmax(0,1fr))}
        .np-gallery[data-columns="2"]{grid-template-columns:repeat(2,minmax(0,1fr))}
        .np-gallery[data-columns="3"]{grid-template-columns:repeat(3,minmax(0,1fr))}
        .np-gallery[data-columns="4"]{grid-template-columns:repeat(4,minmax(0,1fr))}
        .np-gallery[data-columns="5"]{grid-template-columns:repeat(5,minmax(0,1fr))}
        .np-gallery[data-columns="6"]{grid-template-columns:repeat(6,minmax(0,1fr))}
        .np-gallery[data-columns="7"]{grid-template-columns:repeat(7,minmax(0,1fr))}
        .np-gallery[data-columns="8"]{grid-template-columns:repeat(8,minmax(0,1fr))}
        .np-gallery__item{margin:0}
        .np-gallery__item img{display:block;width:100%;height:100%;aspect-ratio:1/1;object-fit:cover}
        .np-gallery[data-np-gallery-nav]{display:flex;flex-wrap:wrap;--np-gallery-live-columns:var(--np-gallery-columns,3);--np-gallery-column-gap:var(--np-gallery-gap-default,var(--np-style-block-gap,.5em))}
        .np-gallery[data-np-gallery-nav]>.np-image{display:flex;flex:1 1 max(0px,calc((100% - (var(--np-gallery-live-columns) - 1)*var(--np-gallery-column-gap))/var(--np-gallery-live-columns)));flex-direction:column;position:relative;min-width:0}
        .np-gallery[data-np-gallery-nav]>figcaption{flex:0 0 100%}
        @media (width < 600px){.np-gallery[data-np-gallery-nav]{--np-gallery-live-columns:min(2,var(--np-gallery-columns,3))}}
        .np-gallery[data-np-gallery-nav]>.np-image img{height:auto;aspect-ratio:auto;object-fit:fill}
        .np-gallery[data-np-gallery-nav].is-cropped>.np-image>img,.np-gallery[data-np-gallery-nav].is-cropped>.np-image>a,.np-gallery[data-np-gallery-nav].is-cropped>.np-image>a>img{width:100%;height:100%;flex:1 0 0%;object-fit:cover}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image{position:relative}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image:where(:not(.is-style-rounded,.has-custom-border))>figcaption{position:absolute;inset:auto 0 0;max-height:100%;box-sizing:border-box;margin:0;padding:1em;overflow:auto;background:linear-gradient(0deg,rgba(0,0,0,.4),transparent);color:#fff;text-shadow:0 0 1.5px #000;font-size:13px;opacity:1;scrollbar-width:thin;scrollbar-gutter:stable both-edges;scrollbar-color:transparent transparent}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image:where(:not(.is-style-rounded,.has-custom-border,[data-caption-empty="true"]:not(.npe-editing-image-caption))):has(>figcaption)::before{content:"";position:absolute;inset:auto 0 0;height:100%;max-height:3em;pointer-events:none;backdrop-filter:blur(3px);mask-image:linear-gradient(0deg,#000 20%,transparent)}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image>figcaption:is(:hover,:focus-within){scrollbar-color:rgba(255,255,255,.8) transparent}
        @media(hover:none){:is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image>figcaption{scrollbar-color:rgba(255,255,255,.8) transparent}}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image>figcaption a{color:inherit}
        :is(.np-gallery[data-np-gallery-nav],.npe-gallery__grid,.npe-gallery__dynamic)>.np-image:is(.is-style-rounded,.has-custom-border)>figcaption{position:relative;margin:0;padding:10px 10px 9px;color:inherit}
        .np-image-lightbox>.np-image-lightbox__nav{position:absolute;bottom:16px;z-index:2;display:flex;align-items:center;justify-content:center;gap:4px;min-width:40px;min-height:40px;padding:0 8px;color:inherit;font-family:inherit;line-height:1;background:none;border:0;cursor:pointer}
        .np-image-lightbox__nav.is-prev{left:calc(env(safe-area-inset-left) + 16px)}.np-image-lightbox__nav.is-next{right:calc(env(safe-area-inset-right) + 16px)}
        .np-image-lightbox__nav>svg{display:block;fill:currentColor}
        .np-image-lightbox[data-gallery-controls="both"] .np-image-lightbox__nav>svg{width:1.5em;height:1.5em}
        @media(min-width:960px){.np-image-lightbox>.np-image-lightbox__nav{bottom:50%;transform:translateY(-50%)}}
        .np-gallery figcaption{grid-column:1/-1}
        @media (max-width:600px){
        .np-gallery,.np-gallery[data-columns]{grid-template-columns:repeat(2,minmax(0,1fr))}
        }
        .np-buttons{display:flex;flex-wrap:wrap;align-items:center;gap:.75rem}
        :is(.np-buttons,.np-navigation__list).is-content-justification-left{justify-content:flex-start}
        :is(.np-buttons,.np-navigation__list).is-content-justification-center{justify-content:center}
        :is(.np-buttons,.np-navigation__list).is-content-justification-right{justify-content:flex-end}
        :is(.np-buttons,.np-navigation__list).is-content-justification-space-between{justify-content:space-between}
        :is(.np-buttons,.np-navigation__list).are-vertically-aligned-top{align-items:flex-start}
        :is(.np-buttons,.np-navigation__list).are-vertically-aligned-center{align-items:center}
        :is(.np-buttons,.np-navigation__list).are-vertically-aligned-bottom{align-items:flex-end}
        :is(.np-buttons,.np-navigation__list).are-vertically-aligned-stretch{align-items:stretch}
        :is(.np-buttons,.np-navigation__list).is-vertical{flex-direction:column}
        :is(.np-buttons,.np-navigation__list).is-nowrap{flex-wrap:nowrap}
        .np-buttons>.np-button-box{width:var(--np-button-width,auto);flex-basis:var(--np-button-basis,auto)}
        .np-buttons.is-vertical>.np-button-box{width:var(--np-button-vertical,var(--np-button-width,auto))}
        .np-button-box>.np-button{box-sizing:border-box;width:100%}
        :where(button.np-button){font:inherit;border-width:0}
        .np-button{display:inline-block;padding:.6em 1.25em;border-radius:.25em;background:var(--np-color-primary,#111);color:var(--np-color-surface,#fff);text-decoration:none;line-height:1.2}
        .np-button.has-text-align-left{text-align:left}
        .np-button.has-text-align-center{text-align:center}
        .np-button.has-text-align-right{text-align:right}
        .np-button:where(.is-style-outline){background:transparent;border:2px solid currentColor;color:var(--np-color-primary,#111)}
        :where(.np-block-table){overflow-x:auto;margin:0}
        .np-table,.npe-table{width:100%;border-collapse:collapse}
        .np-post-featured-image,.np-post-featured-image>a{position:relative}
        .np-post-featured-image__overlay{position:absolute;inset:0;background:#000;pointer-events:none;border-radius:inherit}
        .np-table thead{border-bottom:3px solid}
        .np-table tfoot{border-top:3px solid}
        .np-table th,.np-table td,.npe-table th,.npe-table td{padding:.5em;border:1px solid}
        .np-block-table.alignleft,.np-block-table.aligncenter,.np-block-table.alignright{display:table;width:auto}
        .np-block-table.is-style-stripes tbody tr:nth-child(odd of :where(:not(.npe-table__header,.npe-table__footer))){background-color:#f0f0f0}
        .np-block-table.is-style-stripes th,.np-block-table.is-style-stripes td{border-color:transparent}
        .np-table caption{caption-side:bottom;margin-top:.5em;font-size:.875em;opacity:.8}
        :where(.np-block-table)>figcaption{margin-top:.5em;font-size:.875em;opacity:.8}
        .np-embed{margin:0}
        .np-embed iframe{display:block;border:0}
        .np-embed:not(.np-embed--wordpress,.np-embed--fixed,.np-embed--rich) iframe{width:100%;height:auto;aspect-ratio:var(--np-embed-ratio,16/9)}
        .np-embed--fixed iframe{max-width:100%}
        .np-embed--social iframe{margin-block:10px}
        .np-embed--social iframe[data-np-social-embed=tumblr]{margin-inline:auto}
        .np-embed--flickr-album iframe,.np-embed--photo img{max-width:100%;height:auto}
        .np-embed--fixed.np-embed--has-size iframe{width:var(--np-embed-width);height:var(--np-embed-height)}
        .np-embed--rich iframe{width:100%}
        :is(.np-embed--rich,.np-embed--spotify-responsive) iframe{border-radius:12px}
        .np-embed--rich.np-embed--has-size iframe{height:var(--np-embed-height)}
        .np-embed.wp-embed-aspect-21-9{--np-embed-ratio:21/9}
        .np-embed.wp-embed-aspect-18-9{--np-embed-ratio:18/9}
        .np-embed.wp-embed-aspect-16-9{--np-embed-ratio:16/9}
        .np-embed.wp-embed-aspect-4-3{--np-embed-ratio:4/3}
        .np-embed.wp-embed-aspect-1-1{--np-embed-ratio:1/1}
        .np-embed.wp-embed-aspect-9-16{--np-embed-ratio:9/16}
        .np-embed.wp-embed-aspect-1-2{--np-embed-ratio:1/2}
        .np-embed.np-embed--spotify-responsive{--np-embed-ratio:21/9}
        .np-embed.np-embed--mixcloud-responsive{--np-embed-ratio:21/9}
        .np-separator{border:0;border-bottom:1px solid currentColor;height:0}
        :is(hr,.np-separator).is-style-wide{width:100%}
        :is(hr,.np-separator).is-style-dots{width:auto;border:0;background:none!important;height:auto;text-align:center}
        :is(hr,.np-separator).is-style-dots::before{content:"···";font:1.5em/1 serif;letter-spacing:1em;padding-left:1em}
        ul.is-style-checkmark-list{list-style-type:"✓"}
        :is(hr,.np-separator).has-css-opacity{opacity:.4}
        .np-video{margin:0}
        .np-video video{display:block;width:100%;height:auto}
        .np-image{margin:0 0 1.5em}
        .np-image img{display:block;max-width:100%;height:auto}
        .np-image:where(.is-style-rounded){border-radius:9999px}
        .np-image:where(.is-style-rounded) :where(a,.npe-image__body,img){border-radius:inherit}
        :where(.np-image,.np-post-featured-image) img{box-sizing:border-box}
        :where(.np-image,.np-post-featured-image) img:where(.has-border-color,[style^="border-color"],[style*=";border-color"],[style*="; border-color"],[style^="border-width"],[style*=";border-width"],[style*="; border-width"]),
        :where(.np-post-featured-image__overlay):where(.has-border-color,[style*=";border-width"]){border-style:solid}
        .np-image.aligncenter img{margin-left:auto;margin-right:auto}
        .np-image.alignleft,.np-image.alignright{max-width:50%}
        .np-image:is(.alignleft,.alignright,.aligncenter):where(:not(.np-gallery__item)){display:table}
        .np-image:is(.alignleft,.alignright,.aligncenter):where(:not(.np-gallery__item))>figcaption{display:table-caption;caption-side:bottom}
        .np-image figcaption,.np-gallery figcaption{margin-top:.5em;font-size:.875em;opacity:.8;text-align:center}
        .np-image>figcaption{margin-bottom:1em}
        .np-image:has(>.np-image__enlarge){position:relative}
        .np-image:where(:not(.np-gallery__item)):has(>.np-image__enlarge){display:flow-root}
        .np-image:has(>.np-image__enlarge)>img{cursor:zoom-in}
        .np-image>.np-image__enlarge{position:absolute;top:16px;right:16px;z-index:1;display:flex;align-items:center;justify-content:center;width:20px;height:20px;min-width:0;min-height:0;margin:0;padding:0;border:0;border-radius:4px;background:rgba(90,90,90,.25);backdrop-filter:blur(16px) saturate(180%);color:#fff;cursor:zoom-in;opacity:0}
        .np-image>img:hover+.np-image__enlarge,.np-image>.np-image__enlarge:hover,.np-image>.np-image__enlarge:focus{opacity:1}
        .np-image>.np-image__enlarge:hover{cursor:pointer}
        .np-image>.np-image__enlarge:focus-visible{outline:3px auto -webkit-focus-ring-color;outline-offset:3px}
        .np-image-lightbox{position:fixed;inset:0;box-sizing:border-box;width:100%;height:100vh;height:100dvh;max-width:none;max-height:none;margin:0;padding:0;border:0;overflow:hidden;background:transparent;color:var(--np-color-contrast,#111);cursor:zoom-out;outline:none;overscroll-behavior:contain;touch-action:none}
        .np-image-lightbox[open]{display:flex;align-items:center;justify-content:center}
        .np-image-lightbox::backdrop{background:color-mix(in srgb,var(--np-color-base,var(--np-color-surface,#fff)) 90%,transparent)}
        .np-image-lightbox>.np-image-lightbox__image{display:block;flex:none;max-width:none;max-height:none;margin:0;object-fit:contain}
        .np-image-lightbox>.np-image-lightbox__close{position:absolute;top:calc(env(safe-area-inset-top) + 16px);right:calc(env(safe-area-inset-right) + 16px);z-index:1;display:flex;align-items:center;justify-content:center;gap:8px;min-width:40px;min-height:40px;margin:0;padding:0 4px;border:0;border-radius:0;background:none;color:inherit;font-family:inherit;line-height:1;cursor:pointer}
        .np-image-lightbox>:is(.np-image-lightbox__close,.np-image-lightbox__nav){font-size:13.3333px}
        .np-image-lightbox__close>svg{display:block;fill:currentColor}
        .np-image-lightbox[data-gallery-controls="both"] .np-image-lightbox__close>svg{width:1em;height:1em}
        .np-image-lightbox__close:focus-visible{outline:2px solid currentColor;outline-offset:2px}
        @media (prefers-reduced-motion:no-preference){
        .np-image>.np-image__enlarge{transition:opacity .2s ease}
        .np-image__lightbox-source{visibility:hidden}
        .np-image-lightbox::backdrop{animation:np-lightbox-fade-in .4s both}
        .np-image-lightbox.is-closing::backdrop{animation:np-lightbox-fade-out .4s both}
        }
        @keyframes np-lightbox-fade-in{from{opacity:0}to{opacity:1}}
        @keyframes np-lightbox-fade-out{from{opacity:1}to{opacity:0}}
        .np-post-template{list-style:none;margin:0;padding:0;display:block}
        .np-post-template:is(.is-layout-flow,.is-layout-constrained)>li{margin-block-start:var(--np-parent-block-gap,var(--np-style-block-gap,1.25em));margin-block-end:0}
        .np-post-template:is(.is-layout-flow,.is-layout-constrained)>li:first-child{margin-block-start:0}
        .np-post-template.is-grid:not(.is-layout-flow,.is-layout-constrained,.is-layout-grid){display:grid;grid-template-columns:repeat(auto-fill,minmax(14rem,1fr))}
        .np-post-template__item{margin:0}
        .np-query-pagination{display:flex;flex-wrap:wrap;align-items:center;gap:var(--np-style-block-gap,1.2rem)}
        .np-query-pagination>*{margin:0}
        .np-query-pagination-previous,.np-query-pagination-next{text-decoration:underline}
        .np-query-pagination>.np-query-pagination-previous:first-child{margin-inline-end:var(--np-query-pagination-edge-margin,0px)}
        .np-query-pagination>.np-query-pagination-next:last-of-type{margin-inline-start:var(--np-query-pagination-edge-margin,0px)}
        :where(.np-query-pagination:not(.np-comments-pagination)>.np-query-pagination-previous>.np-query-pagination__arrow,.np-query-pagination:not(.np-comments-pagination)>.np-query-pagination-next>.np-query-pagination__arrow){display:inline-block}
        :where(.np-query-pagination:not(.np-comments-pagination)>.np-query-pagination-previous)>.np-query-pagination__arrow{margin-inline-end:1ch}
        :where(.np-query-pagination:not(.np-comments-pagination)>.np-query-pagination-next)>.np-query-pagination__arrow{margin-inline-start:1ch}
        .np-query-pagination .screen-reader-text{border:0;clip:rect(1px,1px,1px,1px);clip-path:inset(50%);height:1px;margin:-1px;overflow:hidden;padding:0;position:absolute;width:1px;white-space:nowrap}
        .np-post-featured-image{margin:0 0 .75em}
        .np-post-featured-image img{display:block;max-width:100%;height:auto}
        :where(.np-post-featured-image) img[sizes^="auto,"]{contain-intrinsic-size:3000px 1500px}
        .np-post-date{font-size:.875em;opacity:.8}
        .np-post-title{word-break:break-word;box-sizing:border-box}
        :where(.np-post-template > li:not(.is-layout-flow,.is-layout-constrained,.is-layout-flex,.is-layout-grid))>:is(p,.np-post-title:where(h1,h2,h3,h4,h5,h6)):where(:not([class*="has-margin-top-"])){margin-block-start:revert}
        :where(.np-post-template > li:not(.is-layout-flow,.is-layout-constrained,.is-layout-flex,.is-layout-grid))>:is(p,.np-post-title:where(h1,h2,h3,h4,h5,h6)):where(:not([class*="has-margin-bottom-"])){margin-block-end:revert}
        .np-post-title :where(a){display:inline-block;font-family:inherit;font-size:inherit;font-style:inherit;font-weight:inherit;letter-spacing:inherit;line-height:inherit;text-decoration:inherit}
        :where(.np-post-excerpt){box-sizing:border-box}
        :where(.np-post-excerpt:not(:is(.is-layout-flow,.is-layout-constrained)>*)){margin-top:var(--np-style-block-gap);margin-bottom:var(--np-style-block-gap)}
        .np-post-excerpt__excerpt{margin-top:0;margin-bottom:0}
        .np-post-excerpt__more-text{margin-top:var(--np-style-block-gap);margin-bottom:0}
        .np-post-excerpt__more-link{display:inline-block}
        .np-post-author-name{box-sizing:border-box}
        .np-post-author-biography{box-sizing:border-box;white-space:pre-wrap}
        .np-post-comments-count,.np-post-comments-link,.np-post-time-to-read{box-sizing:border-box}
        .np-post-content{display:flow-root}
        :where(img[class*=wp-image-]){max-width:100%;height:auto}
        :where(.wp-caption){max-width:100%}
        :where(.np-post-content,.entry-content,.entry,.np-region,.np-group,.np-column,.np-block-latest-posts__post-full-content,.np-term-description,.np-comment-content,.wp-block-comment-content,.npe-doc) :where(img:not(.avatar,.comment-avatar,.np-block-avatar__image),video){max-width:100%;height:auto}
        :where(.np-post-content,.entry-content,.entry,.np-region,.np-group,.np-column,.np-block-latest-posts__post-full-content,.np-term-description,.np-comment-content,.wp-block-comment-content,.npe-doc) :where(audio,iframe){max-width:100%}
        .np-post-author{display:flex;flex-wrap:wrap;box-sizing:border-box}
        .np-post-author__byline{width:100%;margin-top:0;margin-bottom:0;font-size:.5em}
        .np-post-author__avatar{margin-right:1em}
        .np-post-author__bio{margin-bottom:.7em;font-size:.7em}
        .np-post-author__content{flex-grow:1;flex-basis:0}
        .np-post-author__name{margin:0}
        .np-navigation{position:relative;--np-navigation-text:initial;--np-navigation-background:initial;--np-navigation-popup-text:initial;--np-navigation-popup-background:initial}
        .np-navigation>.np-navigation__open[hidden],.np-navigation>.np-navigation__list[hidden],.np-navigation>.np-navigation__dialog:not([open]){display:none!important}
        .np-navigation>.np-navigation__open,.np-navigation__dialog>.np-navigation__close{display:flex;align-items:center;justify-content:center;min-width:24px;min-height:24px;margin:0;padding:0;border:0;border-radius:0;background:transparent;color:inherit;font:inherit;cursor:pointer}
        .np-navigation>.np-navigation__open:focus-visible,.np-navigation__dialog>.np-navigation__close:focus-visible{outline:2px solid currentColor;outline-offset:2px}
        .np-navigation>.np-navigation__dialog{position:fixed;inset:0;box-sizing:border-box;width:100%;height:100vh;height:100dvh;max-width:none;max-height:none;margin:0;padding:1rem 1.875rem;overflow:auto;overscroll-behavior:contain;border:0;font:inherit;line-height:1.4;background:var(--np-navigation-popup-background,var(--np-navigation-background,var(--np-color-base,var(--np-color-surface,#fff))));color:var(--np-navigation-popup-text,var(--np-navigation-text,var(--np-color-contrast,#111)))}
        .np-navigation>.np-navigation__dialog::backdrop{background:transparent}
        .np-navigation__dialog>.np-navigation__close{position:absolute;top:1rem;inset-inline-end:1.875rem}
        .np-navigation>.np-navigation__dialog:has(>.np-navigation__overlay-content){padding:0;line-height:inherit;background:var(--np-navigation-background,transparent);color:inherit}
        .np-navigation__overlay-content{width:100%}
        :where(.np-navigation__custom-close){display:inline-flex;align-items:center;justify-content:center;gap:.5em;min-width:24px;min-height:24px;margin:0;padding:0;border:0;border-radius:0;background:transparent;color:inherit;font:inherit;cursor:pointer}
        .np-navigation__custom-close:focus-visible{outline:2px solid currentColor;outline-offset:2px}
        .np-navigation__dialog>.np-navigation__list{display:flex;flex-direction:column;justify-content:flex-start;align-items:var(--np-navigation-overlay-align,flex-start);padding-block-start:3.5rem}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation-submenu--interactive{display:flex;flex-direction:column;align-items:var(--np-navigation-overlay-align,flex-start);gap:var(--np-style-block-gap,1.2rem)}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation__toggle:not([data-trigger=click]){display:none!important}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation__toggle[data-trigger=click]{margin:0;min-height:0}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation__toggle[data-trigger=click] .np-navigation__indicator{display:none}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation-submenu--interactive>.np-navigation__submenu-list{position:static;display:flex;flex-direction:column;align-items:var(--np-navigation-overlay-align,flex-start);gap:var(--np-style-block-gap,1.2rem);min-width:0;max-width:none;margin:0;padding:0;border:0;background:transparent;color:inherit}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) .np-navigation-submenu--interactive>.np-navigation__submenu-list>.np-navigation-item>.np-navigation-item__content{padding:0}

        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) a.np-navigation-item__content{color:inherit;text-decoration:none}
        .np-navigation__dialog:where(:not(:has(>.np-navigation__overlay-content))) a.np-navigation-item__content:hover{text-decoration:underline}
        .np-navigation__list{display:flex;flex-wrap:wrap;align-items:center;gap:var(--np-style-block-gap,1.2rem);list-style:none;margin:0;padding:0}
        .np-navigation>.np-navigation__list.is-layout-flex{flex-grow:1}
        .np-navigation__list.is-content-justification-center{--np-navigation-overlay-align:center}
        .np-navigation__list.is-content-justification-right{--np-navigation-overlay-align:flex-end}
        .np-navigation__list.is-content-justification-space-between{--np-navigation-overlay-align:normal}
        .np-navigation-item--page-list{display:contents;flex-flow:inherit;justify-content:inherit;align-items:inherit;gap:inherit}
        .np-page-list{box-sizing:border-box}.np-page-list.is-navigation-child{display:flex;flex-flow:inherit;justify-content:inherit;align-items:inherit;gap:inherit;list-style:none;margin:0;padding:0}.np-page-list:not(.is-navigation-child) .np-navigation__submenu-list{list-style:revert;margin-block:0;padding-inline-start:revert}
        .np-navigation__submenu-list{list-style:none;margin:0;padding-inline-start:1em}
        .np-navigation-submenu--always{display:flex;flex-flow:inherit;justify-content:inherit;align-items:inherit;gap:var(--np-style-block-gap,1.2rem)}
        .np-navigation-submenu--always>.np-navigation__submenu-list{display:flex;flex-direction:column;flex-basis:100%;gap:var(--np-style-block-gap,1.2rem);padding-inline:var(--np-style-block-gap,1.2rem)}
        .np-navigation-submenu--interactive{position:relative;display:flex;align-items:center}
        .np-navigation__toggle[hidden],.np-navigation__submenu-list[hidden]{display:none!important}
        .np-navigation__toggle{display:inline-flex;align-items:center;justify-content:center;margin:0 0 0 .25em;padding:0;border:0;background:transparent;color:inherit;font:inherit;cursor:pointer;min-width:1.25em;min-height:1.25em}
        .np-navigation__toggle:focus-visible{outline:2px solid currentColor;outline-offset:2px}
        .np-navigation__indicator{display:inline-flex;align-items:center}.np-navigation__indicator svg{display:block;width:.6em;height:.6em}
        .np-navigation-submenu--interactive:has(>.np-navigation__toggle[data-trigger=click]:not([hidden]))>.np-navigation-item__content{display:none}
        .np-navigation__toggle[data-indicator=none]>.np-navigation__indicator{display:none}
        .np-navigation__toggle[data-indicator=none]:not([data-trigger=click]):not(:focus-visible){position:absolute;width:1px;height:1px;min-width:0;min-height:0;overflow:hidden;clip-path:inset(50%)}
        .np-navigation-submenu--interactive>.np-navigation__submenu-list{position:absolute;inset-block-start:100%;inset-inline-start:0;z-index:2;min-width:200px;max-width:calc(100vw - 2rem);padding:0;background:var(--np-navigation-popup-background,var(--np-navigation-background,var(--np-color-base,var(--np-color-surface,#fff))));color:var(--np-navigation-popup-text,var(--np-navigation-text,var(--np-color-contrast,#111)));border:1px solid color-mix(in srgb,currentColor 15%,transparent)}
        .np-navigation-submenu--interactive>.np-navigation__submenu-list :where(a.np-navigation-item__content){color:inherit}
        .np-navigation-submenu--interactive>.np-navigation__submenu-list>.np-navigation-item>.np-navigation-item__content{display:block;flex:1;padding:.5em 1em}
        .np-navigation__submenu-list .np-navigation__toggle{margin-inline-end:.25em}
        @media(min-width:782px){.np-navigation__submenu-list .np-navigation-submenu--interactive>.np-navigation__submenu-list{inset-block-start:-1px;inset-inline-start:100%}.np-navigation__submenu-list :is(.np-navigation__toggle>span,.np-navigation__always-indicator){transform:rotate(-90deg)}}
        .np-navigation__overlay-content .np-navigation-submenu--interactive>.np-navigation__submenu-list{inset-inline-start:0;inset-inline-end:auto}

        """ + TableBorderCss();
}
