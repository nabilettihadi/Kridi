import 'package:flutter/material.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Version gratuite: 15 zboun. Premium: bla limite.
/// TODO: rbet "isPremium" b Google Play Billing (package in_app_purchase) 9bel ma tlanci l'app.
class Premium {
  static const freeLimit = 15;

  static Future<bool> isPremium() async =>
      (await SharedPreferences.getInstance()).getBool('premium') ?? false;

  static Future<bool> canAddClient(int currentCount) async =>
      currentCount < freeLimit || await isPremium();
}

Future<void> showPremiumDialog(BuildContext context) => showDialog(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('كريدي بريميوم ⭐'),
        content: const Text(
          'النسخة المجانية فيها ${Premium.freeLimit} زبون.\n\n'
          'بريميوم ب 29 درهم فالشهر:\n'
          '• زبناء بلا حدود\n'
          '• نسخة احتياطية (Backup)\n'
          '• تقارير شهرية',
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c), child: const Text('من بعد')),
          FilledButton(
            onPressed: () {
              Navigator.pop(c);
              ScaffoldMessenger.of(context).showSnackBar(
                const SnackBar(content: Text('الاشتراك غادي يكون متوفر قريبا')),
              );
            },
            child: const Text('اشترك'),
          ),
        ],
      ),
    );
