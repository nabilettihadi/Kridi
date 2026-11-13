import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';

import 'screens/home_screen.dart';

void main() => runApp(const KridiApp());

class KridiApp extends StatelessWidget {
  const KridiApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'كريدي',
      debugShowCheckedModeBanner: false,
      locale: const Locale('ar', 'MA'),
      supportedLocales: const [Locale('ar', 'MA')],
      localizationsDelegates: const [
        GlobalMaterialLocalizations.delegate,
        GlobalWidgetsLocalizations.delegate,
        GlobalCupertinoLocalizations.delegate,
      ],
      theme: ThemeData(
        colorSchemeSeed: const Color(0xFF0F7B5F),
        useMaterial3: true,
      ),
      home: const HomeScreen(),
    );
  }
}
