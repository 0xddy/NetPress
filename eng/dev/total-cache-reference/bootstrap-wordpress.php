<?php
$_SERVER['HTTP_HOST'] = '127.0.0.1:8097';
$_SERVER['SERVER_NAME'] = '127.0.0.1';
$_SERVER['SERVER_PORT'] = 8097;
$_SERVER['REQUEST_URI'] = '/';
$_SERVER['SERVER_SOFTWARE'] = getenv('NETPRESS_REFERENCE_SERVER_SOFTWARE') ?: 'Caddy';

$install = getenv('NETPRESS_REFERENCE_PHASE') === 'install';
if ($install) {
    define('WP_INSTALLING', true);
} else {
    define('WP_ADMIN', true);
}
$wordpressRoot = getenv('NETPRESS_REFERENCE_WORDPRESS') ?: '/var/www/html';
require $wordpressRoot . '/wp-load.php';
require ABSPATH . 'wp-admin/includes/upgrade.php';
require_once ABSPATH . 'wp-admin/includes/plugin.php';

if ($install && !is_blog_installed()) {
    $passwordFile = getenv('NETPRESS_REFERENCE_PASSWORD_FILE') ?: '/run/netpress-reference/password';
    $password = trim(file_get_contents($passwordFile));
    wp_install('Total Cache Reference', 'audit', 'audit@example.invalid', false, '', $password, 'en_US');
    update_option('siteurl', 'http://127.0.0.1:8097');
    update_option('home', 'http://127.0.0.1:8097');
}
if ($install) {
    exit(0);
}

$user = get_user_by('login', 'audit');
wp_set_current_user($user->ID);

$archive = getenv('NETPRESS_REFERENCE_ARCHIVE') ?: '/tmp/netpress-w3-total-cache.2.11.0.zip';
$plugin = 'w3-total-cache/w3-total-cache.php';
$pluginPath = WP_PLUGIN_DIR . '/' . $plugin;
if (!file_exists($pluginPath)) {
    $zip = new ZipArchive();
    if ($zip->open($archive) !== true || !$zip->extractTo(WP_PLUGIN_DIR)) {
        throw new RuntimeException('无法解压经过校验的 W3 Total Cache 发布包');
    }
    $zip->close();
}
$pluginVersion = get_plugin_data($pluginPath, false, false)['Version'];
if (get_bloginfo('version') !== '7.1.3' || $pluginVersion !== '2.11.0') {
    throw new RuntimeException('WordPress 或插件版本与参考站约定不符');
}
if (!is_plugin_active($plugin)) {
    $result = activate_plugin($plugin);
    if (is_wp_error($result)) {
        throw new RuntimeException('插件激活失败：' . $result->get_error_code());
    }
}

$fixture = get_page_by_path('cache-fixture', OBJECT, 'post');
if (!$fixture) {
    $wp_rewrite->set_permalink_structure('/%postname%/');
    flush_rewrite_rules(true);
    $fixtureId = wp_insert_post([
        'post_name' => 'cache-fixture',
        'post_title' => 'Total Cache Fixture',
        'post_content' => '<!-- wp:paragraph --><p>NETPRESS_CACHE_FIXTURE_V1</p><!-- /wp:paragraph -->',
        'post_status' => 'publish',
        'post_type' => 'post',
        'post_author' => $user->ID,
    ], true);
    if (is_wp_error($fixtureId)) {
        throw new RuntimeException('夹具创建失败：' . $fixtureId->get_error_code());
    }
} else {
    $fixtureId = $fixture->ID;
}

echo wp_json_encode([
    'wordpress' => get_bloginfo('version'),
    'plugin' => $pluginVersion,
    'pluginActive' => is_plugin_active($plugin),
    'site' => home_url('/'),
    'fixture' => ['id' => $fixtureId, 'url' => get_permalink($fixtureId)],
], JSON_UNESCAPED_SLASHES | JSON_PRETTY_PRINT) . PHP_EOL;
