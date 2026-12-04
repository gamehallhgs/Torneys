import 'package:flutter/material.dart';

import '../../core/auth_scope.dart';

/// Capa do torneio (imagem protegida: precisa do token da sessão). Se falhar a carregar, não mostra nada.
class TournamentCover extends StatelessWidget {
  const TournamentCover({super.key, required this.tournamentId, this.thumb = false, this.height = 140});

  final String tournamentId;
  final bool thumb;
  final double height;

  @override
  Widget build(BuildContext context) {
    final api = AuthScope.of(context).api;
    final token = api.accessToken;
    final url = '${api.baseUrl}/api/v1/tournaments/$tournamentId/cover${thumb ? '?size=thumb' : ''}';
    return ClipRRect(
      borderRadius: BorderRadius.circular(14),
      child: SizedBox(
        height: height,
        width: double.infinity,
        child: Image.network(
          url,
          fit: BoxFit.cover,
          headers: {if (token != null) 'Authorization': 'Bearer $token'},
          semanticLabel: 'Imagem do torneio',
          errorBuilder: (_, __, ___) => const SizedBox.shrink(),
          loadingBuilder: (_, child, progress) =>
              progress == null ? child : const ColoredBox(color: Color(0x14FFFFFF)),
        ),
      ),
    );
  }
}
