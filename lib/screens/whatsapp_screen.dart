import 'package:flutter/material.dart';

import '../format.dart';
import '../sync.dart';

/// Liaison avec le bot WhatsApp : le commerçant envoie des messages ou des
/// vocaux en darija et le carnet se met à jour tout seul.
class WhatsAppScreen extends StatefulWidget {
  const WhatsAppScreen({super.key});

  @override
  State<WhatsAppScreen> createState() => _WhatsAppScreenState();
}

class _WhatsAppScreenState extends State<WhatsAppScreen> {
  final _url = TextEditingController();
  final _token = TextEditingController();
  final sync = SyncService.instance;
  bool _linked = false;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    _linked = await sync.isLinked;
    _url.text = await sync.serverUrl;
    await sync.loadLastSync();
    if (mounted) setState(() {});
  }

  String _message(SyncResult r) => switch (r) {
    SyncResult.ok => 'تمت المزامنة ✅',
    SyncResult.unauthorized => 'الرمز ماشي صحيح',
    SyncResult.offline => 'ما قدرناش نوصلو للسيرفر. شوف الأنترنيت والعنوان.',
    SyncResult.notLinked => 'التطبيق ماشي مربوط',
  };

  Future<void> _run(Future<SyncResult> Function() action) async {
    setState(() => _busy = true);
    final r = await action();
    _linked = await sync.isLinked;
    if (!mounted) return;
    setState(() => _busy = false);
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(_message(r))));
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Scaffold(
      appBar: AppBar(title: const Text('كريدي ف واتساب')),
      body: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Container(
            padding: const EdgeInsets.all(16),
            decoration: BoxDecoration(color: scheme.primaryContainer, borderRadius: BorderRadius.circular(16)),
            child: const Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  '🎙️ هضر ولا كتب ف واتساب، والكناش كيتعمر بوحدو',
                  style: TextStyle(fontWeight: FontWeight.bold, fontSize: 16),
                ),
                SizedBox(height: 8),
                Text('صيفط للرقم ديال كريدي ميساج ولا ڤوكال بالدارجة:'),
                SizedBox(height: 8),
                Text(
                  '• زيد 50 درهم لمحمد خدا زيت وسكر\n• محمد خلص 100\n• شحال على محمد\n• شكون اللي عليه\n• فكر محمد\n• الغي',
                ),
              ],
            ),
          ),
          const SizedBox(height: 24),
          if (!_linked) ...[
            Text('ربط التطبيق', style: Theme.of(context).textTheme.titleMedium),
            const SizedBox(height: 8),
            const Text('دخل العنوان والرمز اللي عطاوك ملي سجلتي الحانوت ديالك.'),
            const SizedBox(height: 12),
            TextField(
              controller: _url,
              keyboardType: TextInputType.url,
              textDirection: TextDirection.ltr,
              decoration: const InputDecoration(
                labelText: 'عنوان السيرفر',
                hintText: 'https://kridi.example.com',
                border: OutlineInputBorder(),
              ),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _token,
              textDirection: TextDirection.ltr,
              decoration: const InputDecoration(labelText: 'الرمز (token)', border: OutlineInputBorder()),
            ),
            const SizedBox(height: 16),
            FilledButton.icon(
              onPressed: _busy ? null : () => _run(() => sync.link(_url.text, _token.text)),
              icon: _busy
                  ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
                  : const Icon(Icons.link),
              label: const Text('ربط'),
            ),
          ] else ...[
            ListTile(
              leading: Icon(Icons.check_circle, color: Colors.green.shade700),
              title: const Text('التطبيق مربوط مع واتساب'),
              subtitle: ValueListenableBuilder(
                valueListenable: sync.lastSync,
                builder: (_, d, _) => Text(d == null ? 'ما تزامن حتى مرة' : 'آخر مزامنة: ${dateFr(d)}'),
              ),
            ),
            const SizedBox(height: 8),
            FilledButton.icon(
              onPressed: _busy ? null : () => _run(sync.sync),
              icon: const Icon(Icons.sync),
              label: const Text('زامن دابا'),
            ),
            const SizedBox(height: 8),
            TextButton.icon(
              onPressed: _busy
                  ? null
                  : () async {
                      await sync.unlink();
                      await _load();
                    },
              icon: const Icon(Icons.link_off),
              label: const Text('فك الربط'),
            ),
          ],
        ],
      ),
    );
  }
}
