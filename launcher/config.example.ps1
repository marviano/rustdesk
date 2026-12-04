# Salin file ini menjadi config.local.ps1 lalu isi nilainya. config.local.ps1 tidak ikut di-commit
# (lihat .gitignore), jadi IP, kunci server, dan alamat update tidak masuk ke repo publik.

# Alamat server RustDesk (hbbs = ID/rendezvous, hbbr = relay), IP atau nama host.
$Server = '203.0.113.10'

# Kunci publik server: isi file id_ed25519.pub milik hbbs (mis. /opt/rustdesk/data/id_ed25519.pub).
$Key = 'ISI_DENGAN_KUNCI_PUBLIK_HBBS'

# URL folder update di web server (harus diakhiri "/"). Launcher mengambil version.txt dan
# installer dari sini; build fork RustDesk ada di subfolder rustdesk/.
$UpdateBase = 'https://example.com/rustdesk-remote/'

# Alias SSH ke server (lihat ~/.ssh/config) dan folder web yang menyajikan $UpdateBase.
$SshHost = 'vps'
$RemoteDir = '/var/www/rustdesk-remote'
