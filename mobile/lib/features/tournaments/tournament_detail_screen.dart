import 'package:flutter/material.dart';

import '../../core/auth_scope.dart';
import '../../core/error_messages.dart';
import '../../core/format.dart';
import '../../core/theme.dart';
import '../../widgets/gh_widgets.dart';
import '../games/game_detail_screen.dart';
import '../games/game_models.dart';
import '../games/game_widgets.dart';
import '../games/games_repository.dart';
import '../games/tournament_hub_screen.dart';
import '../teams/create_team_screen.dart';
import '../teams/team_lobby_screen.dart';
import '../teams/team_models.dart';
import '../voting/results_widgets.dart';
import '../voting/voting_models.dart';
import '../voting/voting_repository.dart';
import 'tournament_card.dart';
import 'tournament_cover.dart';
import 'tournament_models.dart';
import 'tournaments_repository.dart';

class TournamentDetailScreen extends StatefulWidget {
  const TournamentDetailScreen({
    super.key,
    required this.tournamentId,
    required this.initialName,
  });

  final String tournamentId;
  final String initialName;

  @override
  State<TournamentDetailScreen> createState() => _TournamentDetailScreenState();
}

class _TournamentDetailScreenState extends State<TournamentDetailScreen> {
  TournamentDetail? _detail;
  TournamentResults? _results;
  NextGames? _next;
  late VotingRepository _votingRepo;
  String? _error;
  bool _started = false;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (!_started) {
      _started = true;
      _load();
    }
  }

  Future<void> _load() async {
    setState(() {
      _error = null;
      _detail = null;
    });
    try {
      final api = AuthScope.of(context).api;
      _votingRepo = VotingRepository(api);
      final detail = await TournamentsRepository(api).detail(widget.tournamentId);
      if (mounted) {
        setState(() => _detail = detail);
      }
      if (detail.summary.status == 'finished') {
        await _loadResults();
      } else if (detail.summary.status == 'ongoing') {
        await _loadNext();
      }
    } catch (e) {
      debugPrint('[GameHall] detalhe do torneio falhou: $e');
      if (mounted) {
        setState(() => _error = friendlyError(e));
      }
    }
  }

  /// Próximo jogo (torneio a decorrer). Se falhar, a página continua sem esta secção.
  Future<void> _loadNext() async {
    try {
      final n = await GamesRepository(AuthScope.of(context).api).nextGames(widget.tournamentId);
      if (mounted) {
        setState(() => _next = n);
      }
    } catch (e) {
      debugPrint('[GameHall] próximo jogo falhou: $e');
    }
  }

  /// Pódio, prémios e votação (só torneios terminados). Se falhar, a página continua sem estas secções.
  Future<void> _loadResults() async {
    try {
      final r = await _votingRepo.results(widget.tournamentId);
      if (mounted) {
        setState(() => _results = r);
      }
    } catch (e) {
      debugPrint('[GameHall] resultados do torneio falharam: $e');
    }
  }

  Future<void> _openTeam(String teamId) async {
    await Navigator.of(context).push(
      MaterialPageRoute<void>(builder: (_) => TeamLobbyScreen(teamId: teamId)),
    );
    if (mounted) {
      await _load();
    }
  }

  Future<void> _createTeam(TournamentDetail d) async {
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => CreateTeamScreen(
          tournamentId: d.summary.id,
          tournamentName: d.summary.name,
          takenColors: d.teams.map((t) => t.colorHex).toList(),
        ),
      ),
    );
    if (mounted) {
      await _load();
    }
  }

  /// Torneio terminado: Informação, Regras, Pódio, Melhor jogador/guarda-redes (ou votação), Equipas, Regulamento.
  /// Os outros estados: Informação, Regras e Equipas.
  List<Widget> _sectionsFor(TournamentDetail d, List<_Section> sections) {
    if (d.summary.status == 'ongoing' && _next != null && !_next!.isEmpty) {
      return [
        NextGamesSection(
          games: _next!,
          onOpenGame: (g) => Navigator.of(context).push(
            MaterialPageRoute<void>(builder: (_) => GameDetailScreen(gameId: g.id)),
          ),
        ),
        ...sections,
      ];
    }
    if (d.summary.status != 'finished') {
      return sections;
    }
    final r = _results;
    return [
      sections[0],
      sections[1],
      if (r != null && r.podium.isNotEmpty) PodiumCard(podium: r.podium),
      if (r?.voting != null)
        VotingPanel(
          key: ValueKey('voting_${r!.voting!.roundNumber}'),
          tournamentId: d.summary.id,
          voting: r.voting!,
          repo: _votingRepo,
          onVoted: _loadResults,
        ),
      if (r != null && r.hasAwards) AwardsRow(bestPlayer: r.bestPlayer, bestGoalkeeper: r.bestGoalkeeper),
      sections[2],
      _Section(
        title: 'Regulamento',
        children: [Text(d.rules, style: const TextStyle(height: 1.5, color: Colors.white70))],
      ),
    ];
  }

  @override
  Widget build(BuildContext context) {
    final d = _detail;
    return GhPage(
      title: 'Torneio',
      children: [
        if (_error != null) ...[
          GhBanner.error(_error!),
          GhButton(label: 'Tentar novamente', onPressed: _load),
        ] else if (d == null) ...[
          Text(
            widget.initialName,
            style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800),
          ),
          const Padding(
            padding: EdgeInsets.all(32),
            child: Center(child: CircularProgressIndicator(color: Colors.white)),
          ),
        ] else
          ..._content(d),
      ],
    );
  }

  List<Widget> _content(TournamentDetail d) {
    final s = d.summary;
    final sections = <_Section>[
      _Section(
        title: 'Informação',
        children: [
          _Fact('Modalidade', TournamentLabels.sport(s.sport)),
          _Fact('Datas', Fmt.dateRange(s.startsOn, s.endsOn)),
          _Fact(
            'Local',
            d.locationAddress == null || d.locationAddress!.isEmpty
                ? s.placeLine
                : '${s.placeLine}\n${d.locationAddress}',
          ),
          if (d.otherVenues.isNotEmpty) _Fact('Outros locais', d.otherVenues.join('\n')),
          _Fact('Idades', '${s.ageLabel} anos'),
          _Fact('Inscrição', '${Fmt.money(s.entryFeeCents)} por equipa'),
          if (s.registrationOpensAt != null && s.registrationOpensAt!.isAfter(DateTime.now()))
            _Fact('Inscrições abrem a', Fmt.dateTime(s.registrationOpensAt!)),
          _Fact('Inscrições até', Fmt.date(s.registrationClosesAt)),
          _Fact('Equipas', TournamentLabels.teamsLine(s.teamsConfirmed, s.maxTeams, s.teamsInFormation)),
          _Fact('Mínimo para o torneio avançar', '${s.minTeams} equipas'),
          _Fact(
            'Jogadores por equipa',
            d.minPlayersPerTeam == d.maxPlayersPerTeam
                ? '${d.minPlayersPerTeam}'
                : '${d.minPlayersPerTeam} a ${d.maxPlayersPerTeam} (titulares e suplentes)',
          ),
        ],
      ),
      _Section(
        title: 'Regras',
        children: [
          _Fact('Formato', TournamentLabels.format(s.format)),
          if (s.format == 'single_elimination' ||
              s.format == 'league_knockout' ||
              s.format == 'groups_knockout')
            _Fact('Jogo do 3.º e 4.º lugar', d.hasThirdPlace ? 'Sim' : 'Não'),
          if (d.tiebreakers.isNotEmpty)
            _Fact(
              'Desempates (por ordem)',
              [
                for (var i = 0; i < d.tiebreakers.length; i++)
                  '${i + 1}. ${TournamentLabels.tiebreaker(d.tiebreakers[i])}',
              ].join('\n'),
            ),
        ],
      ),
      _Section(
        title: 'Equipas (${d.teams.length})',
        children: [
          if (s.status == 'registration_open' && !s.suspended)
            Padding(
              padding: const EdgeInsets.only(bottom: 12),
              child: Text(
                'Qualquer pessoa pode criar equipas. Uma equipa só fica confirmada quando tem o mínimo de '
                'jogadores e todos pagaram: '
                '${s.unlimitedTeams ? 'não há limite de equipas.' : 'ficam no torneio as primeiras ${s.maxTeams} equipas confirmadas.'}',
                style: const TextStyle(color: Colors.white60, fontSize: 12, height: 1.4),
              ),
            ),
          if (d.teams.isEmpty)
            const Text('Ainda não há equipas inscritas.', style: TextStyle(color: Colors.white70)),
          for (final team in d.teams)
            InkWell(
              onTap: () => _openTeam(team.id),
              child: Padding(
                padding: const EdgeInsets.symmetric(vertical: 8),
                child: Row(
                  children: [
                    Container(
                      width: 16,
                      height: 16,
                      decoration: BoxDecoration(
                        color: team.color,
                        shape: BoxShape.circle,
                        border: Border.all(color: Colors.white54),
                      ),
                    ),
                    const SizedBox(width: 10),
                    Expanded(child: Text(team.name, style: const TextStyle(fontSize: 15))),
                    if (team.confirmed)
                      const Tooltip(
                        message: 'Confirmada',
                        child: Icon(Icons.check_circle, size: 18, color: GhColors.success),
                      )
                    else ...[
                      Text(
                        TeamState.label(team.state).toLowerCase(),
                        style: const TextStyle(color: Colors.white54, fontSize: 11),
                      ),
                      const SizedBox(width: 6),
                      Tooltip(
                        message: team.isOpen ? 'Aceita pedidos para entrar' : 'Privada ou fechada',
                        child: Icon(Icons.circle, size: 10, color: team.isOpen ? GhColors.success : GhColors.error),
                      ),
                    ],
                    const SizedBox(width: 6),
                    const Icon(Icons.chevron_right, size: 18, color: Colors.white54),
                  ],
                ),
              ),
            ),
        ],
      ),
    ];
    return [
      if (s.hasCover) ...[
        TournamentCover(tournamentId: s.id, version: s.coverKey, height: 180),
        const SizedBox(height: 16),
      ],
      if (d.myTeam != null) ...[
        _MyTeamCard(
          team: d.myTeam!,
          maxPlayers: d.maxPlayersPerTeam,
          onTap: () => _openTeam(d.myTeam!.id),
        ),
        const SizedBox(height: 16),
      ],
      Text(s.name, style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w800)),
      const SizedBox(height: 4),
      Text(s.organizerName, style: const TextStyle(color: Colors.white60)),
      const SizedBox(height: 12),
      Align(
        alignment: Alignment.centerLeft,
        child: Wrap(
          spacing: 8,
          runSpacing: 6,
          children: [
            StatusChip(status: s.displayStatus(), suspended: s.suspended),
            if (s.showFullFlag) FullFlag(soldOut: s.isSoldOut),
          ],
        ),
      ),
      if (s.suspended) ...[
        const SizedBox(height: 12),
        GhBanner.error(
          s.suspensionReason == null || s.suspensionReason!.isEmpty
              ? 'Torneio suspenso pela organização. Avisamos quando houver novidades.'
              : 'Torneio suspenso pela organização. Motivo: ${s.suspensionReason}',
        ),
      ],
      if (d.description != null && d.description!.isNotEmpty) ...[
        const SizedBox(height: 16),
        Text(d.description!, style: const TextStyle(height: 1.4)),
      ],
      const SizedBox(height: 20),
      ..._sectionsFor(d, sections),
      if (s.status != 'registration_open') ...[
        GhButton(
          label: 'Jogos, classificação e estatísticas',
          secondary: true,
          onPressed: () => Navigator.of(context).push(
            MaterialPageRoute<void>(
              builder: (_) => TournamentHubScreen(
                tournamentId: s.id,
                tournamentName: s.name,
                format: s.format,
              ),
            ),
          ),
        ),
        const SizedBox(height: 12),
      ],
      const SizedBox(height: 8),
      if (d.myTeam != null)
        const SizedBox.shrink()
      else if (d.canCreateTeam) ...[
        GhButton(label: 'Criar equipa', onPressed: () => _createTeam(d)),
        const SizedBox(height: 8),
        const Text(
          'Ou toca numa equipa da lista para ver os jogadores e pedir para entrar.',
          textAlign: TextAlign.center,
          style: TextStyle(color: Colors.white60, fontSize: 12),
        ),
      ] else if (!s.suspended)
        GhBanner.error(TournamentLabels.ineligible(
          d.ineligibleReason,
          minAge: s.minAge,
          maxAge: s.maxAge,
        )),
    ];
  }
}

class _Section extends StatelessWidget {
  const _Section({required this.title, required this.children});

  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    return Container(
      margin: const EdgeInsets.only(bottom: 16),
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: GhColors.fieldFill,
        borderRadius: BorderRadius.circular(20),
        border: Border.all(color: GhColors.fieldBorder),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(title, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w800)),
          const SizedBox(height: 12),
          ...children,
        ],
      ),
    );
  }
}

class _Fact extends StatelessWidget {
  const _Fact(this.label, this.value);

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(label, style: const TextStyle(color: Colors.white60, fontSize: 12)),
          const SizedBox(height: 2),
          Text(value, style: const TextStyle(fontSize: 15, height: 1.3)),
        ],
      ),
    );
  }
}

/// Atalho para o lobby da equipa do utilizador, no topo do torneio.
class _MyTeamCard extends StatelessWidget {
  const _MyTeamCard({required this.team, required this.maxPlayers, required this.onTap});

  final MyTeamBrief team;
  final int maxPlayers;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final members = maxPlayers > 0 ? '${team.membersCount}/$maxPlayers jogadores' : '${team.membersCount} jogadores';
    return Semantics(
      button: true,
      label: 'A tua equipa ${team.name}, $members. Abrir lobby.',
      child: Material(
        color: GhColors.primary.withValues(alpha: 0.25),
        borderRadius: BorderRadius.circular(18),
        child: InkWell(
          borderRadius: BorderRadius.circular(18),
          onTap: onTap,
          child: Container(
            padding: const EdgeInsets.all(14),
            decoration: BoxDecoration(
              borderRadius: BorderRadius.circular(18),
              border: Border.all(color: GhColors.primary, width: 1.5),
            ),
            child: Row(
              children: [
                Container(
                  width: 28,
                  height: 28,
                  decoration: BoxDecoration(
                    color: team.color,
                    shape: BoxShape.circle,
                    border: Border.all(color: Colors.white54),
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      const Text('A tua equipa',
                          style: TextStyle(color: Colors.white70, fontSize: 12)),
                      Text(team.name,
                          overflow: TextOverflow.ellipsis,
                          style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w800)),
                      Text(
                          [members, if (team.isHost) 'Líder', team.confirmed ? 'Confirmada' : 'Por confirmar'].join(' · '),
                          style: const TextStyle(color: Colors.white70, fontSize: 12)),
                    ],
                  ),
                ),
                const Icon(Icons.chevron_right),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
