import 'package:flutter/painting.dart';

import '../teams/team_models.dart';

/// Textos em português dos códigos devolvidos pela API (jogos).
class GameLabels {
  GameLabels._();

  static String status(String code) => switch (code) {
        'scheduled' => 'Agendado',
        'running' => 'A decorrer',
        'finished' => 'Terminado',
        'cancelled' => 'Cancelado',
        'postponed' => 'Adiado',
        _ => code,
      };

  static String stage(String code) => switch (code) {
        'group' => 'Fase de grupos',
        'league' => 'Liga',
        'round' => 'Eliminatórias',
        'third_place' => '3.º e 4.º lugar',
        _ => code,
      };

  static String event(String code) => switch (code) {
        'goal' => 'Golo',
        'assist' => 'Assistência',
        'yellow_card' => 'Cartão amarelo',
        'red_card' => 'Cartão vermelho',
        _ => code,
      };
}

class GameTeam {
  const GameTeam({this.id, this.name, this.colorHex, this.source});

  final String? id;
  final String? name;
  final String? colorHex;

  /// De onde vem a equipa enquanto não se sabe («1.º Grupo A», «Vencedor do jogo 5»).
  final String? source;

  bool get isKnown => id != null;
  String get label => name ?? source ?? 'A definir';
  Color get color => colorHex == null ? const Color(0xFF6F6F6F) : colorFromHex(colorHex!);

  factory GameTeam.fromJson(Map<String, dynamic>? j, {String? source}) => GameTeam(
        id: j?['id']?.toString(),
        name: j?['name'] as String?,
        colorHex: j?['colorHex'] as String?,
        source: source,
      );
}

class Game {
  const Game({
    required this.id,
    required this.stage,
    required this.groupName,
    required this.roundNumber,
    required this.roundLabel,
    required this.matchNumber,
    required this.scheduledAt,
    required this.fieldName,
    required this.status,
    required this.home,
    required this.away,
    required this.homeGoals,
    required this.awayGoals,
    required this.homePenalties,
    required this.awayPenalties,
    required this.highlightsCount,
    this.leg = 0,
    this.tieNumber,
  });

  final String id;
  final String stage;
  final String? groupName;
  final int roundNumber;
  final String? roundLabel;
  final int matchNumber;
  final DateTime? scheduledAt;
  final String? fieldName;
  final String status;
  final GameTeam home;
  final GameTeam away;
  final int? homeGoals;
  final int? awayGoals;
  final int? homePenalties;
  final int? awayPenalties;
  final int highlightsCount;

  /// 0 = jogo único, 1 = ida, 2 = volta.
  final int leg;

  /// Confronto da eliminatória a que o jogo pertence (ida e volta partilham o número).
  final int? tieNumber;

  /// «Ida» / «Volta» (null em jogo único).
  String? get legLabel => switch (leg) { 1 => 'Ida', 2 => 'Volta', _ => null };

  bool get isKnockout => stage == 'round' || stage == 'third_place';
  bool get isLive => status == 'running';
  bool get isFinished => status == 'finished';

  /// Só mostramos resultado em jogos a decorrer ou terminados.
  bool get hasScore =>
      homeGoals != null && awayGoals != null && (status == 'finished' || status == 'running');

  bool get hasPenalties => hasScore && homePenalties != null && awayPenalties != null;

  /// "2 - 1"
  String get scoreText => hasScore ? '$homeGoals - $awayGoals' : 'vs';

  /// "(5-4 g.p.)" quando houve desempate por penáltis.
  String? get penaltiesText => hasPenalties ? '($homePenalties-$awayPenalties g.p.)' : null;

  /// Quem venceu (tendo em conta os penáltis). Null se ainda não há vencedor.
  GameTeam? get winner {
    if (!isFinished || !hasScore) {
      return null;
    }
    if (homeGoals! > awayGoals!) {
      return home;
    }
    if (awayGoals! > homeGoals!) {
      return away;
    }
    if (hasPenalties) {
      return homePenalties! > awayPenalties! ? home : away;
    }
    return null;
  }

  /// Título curto do jogo: "Jornada 2", "Grupo A · Jornada 1", "Final".
  String get title {
    final parts = <String>[
      if (groupName != null && groupName!.isNotEmpty) groupName!,
      roundLabel ?? GameLabels.stage(stage),
      if (legLabel != null) legLabel!,
    ];
    return parts.join(' · ');
  }

  factory Game.fromJson(Map<String, dynamic> j) => Game(
        id: j['id'].toString(),
        stage: (j['stage'] ?? '').toString(),
        groupName: j['groupName'] as String?,
        roundNumber: (j['roundNumber'] as num?)?.toInt() ?? 1,
        roundLabel: j['roundLabel'] as String?,
        matchNumber: (j['matchNumber'] as num?)?.toInt() ?? 1,
        scheduledAt: j['scheduledAt'] == null
            ? null
            : DateTime.parse(j['scheduledAt'].toString()).toLocal(),
        fieldName: j['fieldName'] as String?,
        status: (j['status'] ?? '').toString(),
        home: GameTeam.fromJson(j['home'] is Map ? Map<String, dynamic>.from(j['home'] as Map) : null,
            source: j['homeSource'] as String?),
        away: GameTeam.fromJson(j['away'] is Map ? Map<String, dynamic>.from(j['away'] as Map) : null,
            source: j['awaySource'] as String?),
        homeGoals: (j['homeGoals'] as num?)?.toInt(),
        awayGoals: (j['awayGoals'] as num?)?.toInt(),
        homePenalties: (j['homePenalties'] as num?)?.toInt(),
        awayPenalties: (j['awayPenalties'] as num?)?.toInt(),
        highlightsCount: (j['highlightsCount'] as num?)?.toInt() ?? 0,
        leg: (j['leg'] as num?)?.toInt() ?? 0,
        tieNumber: (j['tieNumber'] as num?)?.toInt(),
      );
}

class GameEvent {
  const GameEvent({
    required this.id,
    required this.teamId,
    required this.playerName,
    required this.type,
    required this.minute,
  });

  final String id;
  final String teamId;
  final String playerName;
  final String type;
  final int? minute;

  factory GameEvent.fromJson(Map<String, dynamic> j) => GameEvent(
        id: j['id'].toString(),
        teamId: j['teamId'].toString(),
        playerName: (j['playerName'] ?? '').toString(),
        type: (j['type'] ?? '').toString(),
        minute: (j['minute'] as num?)?.toInt(),
      );
}

class Highlight {
  const Highlight({
    required this.id,
    required this.url,
    required this.title,
    required this.durationSeconds,
  });

  final String id;
  final String url;
  final String? title;
  final int durationSeconds;

  factory Highlight.fromJson(Map<String, dynamic> j) => Highlight(
        id: j['id'].toString(),
        url: (j['url'] ?? '').toString(),
        title: j['title'] as String?,
        durationSeconds: (j['durationSeconds'] as num?)?.toInt() ?? 0,
      );
}

/// Jogador no plantel de um jogo. [slot] null = suplente; 0 = guarda-redes.
class SquadPlayer {
  const SquadPlayer({required this.displayName, this.position, this.slot});

  final String displayName;
  final String? position;
  final int? slot;

  bool get isStarter => slot != null;

  factory SquadPlayer.fromJson(Map<String, dynamic> j) => SquadPlayer(
        displayName: (j['displayName'] ?? '').toString(),
        position: j['position'] as String?,
        slot: (j['slot'] as num?)?.toInt(),
      );
}

/// Plantel de uma equipa num jogo (por agora o plantel por defeito da equipa).
class Squad {
  const Squad({required this.formation, required this.players, this.isFormal = true});

  /// Plantel formal (formação e titulares definidos pelo líder). Senão é só a lista dos membros, do guarda-redes ao avançado.
  final bool isFormal;
  final String formation;
  final List<SquadPlayer> players;

  List<SquadPlayer> get bench => players.where((p) => !p.isStarter).toList();

  SquadPlayer? atSlot(int slot) {
    for (final p in players) {
      if (p.slot == slot) {
        return p;
      }
    }
    return null;
  }

  static Squad? fromJson(Object? raw) {
    if (raw is! Map) {
      return null;
    }
    final j = Map<String, dynamic>.from(raw);
    return Squad(
      formation: (j['formation'] ?? '').toString(),
      isFormal: j['isFormal'] == true || (j['isFormal'] == null && (j['formation'] ?? '').toString().isNotEmpty),
      players: ((j['players'] as List?) ?? const [])
          .map((e) => SquadPlayer.fromJson(Map<String, dynamic>.from(e as Map)))
          .toList(),
    );
  }
}

class GameDetail {
  const GameDetail({
    required this.game,
    required this.tournamentName,
    required this.events,
    required this.highlights,
    this.homeSquad,
    this.awaySquad,
  });

  final Squad? homeSquad;
  final Squad? awaySquad;

  final Game game;
  final String tournamentName;
  final List<GameEvent> events;
  final List<Highlight> highlights;

  factory GameDetail.fromJson(Map<String, dynamic> j) {
    List<Map<String, dynamic>> list(String key) => ((j[key] as List?) ?? const [])
        .map((e) => Map<String, dynamic>.from(e as Map))
        .toList();
    return GameDetail(
      game: Game.fromJson(Map<String, dynamic>.from(j['game'] as Map)),
      tournamentName: (j['tournamentName'] ?? '').toString(),
      events: list('events').map(GameEvent.fromJson).toList(),
      highlights: list('highlights').map(Highlight.fromJson).toList(),
      homeSquad: Squad.fromJson(j['homeSquad']),
      awaySquad: Squad.fromJson(j['awaySquad']),
    );
  }
}

class StandingRow {
  const StandingRow({
    required this.position,
    required this.teamId,
    required this.name,
    required this.colorHex,
    required this.played,
    required this.won,
    required this.drawn,
    required this.lost,
    required this.goalsFor,
    required this.goalsAgainst,
    required this.goalDifference,
    required this.points,
    required this.yellowCards,
    required this.redCards,
    this.tied = false,
    this.decided = false,
  });

  /// Empate total que o gestor ainda não decidiu.
  final bool tied;

  /// Ordem decidida à mão pelo gestor.
  final bool decided;

  final int position;
  final String teamId;
  final String name;
  final String colorHex;
  final int played;
  final int won;
  final int drawn;
  final int lost;
  final int goalsFor;
  final int goalsAgainst;
  final int goalDifference;
  final int points;
  final int yellowCards;
  final int redCards;

  Color get color => colorFromHex(colorHex);

  /// "+3", "0", "-2"
  String get goalDifferenceText => goalDifference > 0 ? '+$goalDifference' : '$goalDifference';

  factory StandingRow.fromJson(Map<String, dynamic> j) {
    int n(String k) => (j[k] as num?)?.toInt() ?? 0;
    return StandingRow(
      position: n('position'),
      teamId: j['teamId'].toString(),
      name: (j['name'] ?? '').toString(),
      colorHex: (j['colorHex'] ?? '#888888').toString(),
      played: n('played'),
      won: n('won'),
      drawn: n('drawn'),
      lost: n('lost'),
      goalsFor: n('goalsFor'),
      goalsAgainst: n('goalsAgainst'),
      goalDifference: n('goalDifference'),
      points: n('points'),
      yellowCards: n('yellowCards'),
      redCards: n('redCards'),
      tied: j['tied'] == true,
      decided: j['decided'] == true,
    );
  }
}

class StandingsGroup {
  const StandingsGroup({required this.name, required this.rows});

  final String? name;
  final List<StandingRow> rows;
}

class Standings {
  const Standings({required this.tiebreakers, required this.groups});

  final List<String> tiebreakers;
  final List<StandingsGroup> groups;

  factory Standings.fromJson(Map<String, dynamic> j) => Standings(
        tiebreakers: ((j['tiebreakers'] as List?) ?? const []).map((e) => e.toString()).toList(),
        groups: ((j['groups'] as List?) ?? const []).map((e) {
          final m = Map<String, dynamic>.from(e as Map);
          return StandingsGroup(
            name: m['name'] as String?,
            rows: ((m['rows'] as List?) ?? const [])
                .map((r) => StandingRow.fromJson(Map<String, dynamic>.from(r as Map)))
                .toList(),
          );
        }).toList(),
      );
}

class StatLine {
  const StatLine({
    required this.playerName,
    required this.teamId,
    required this.teamName,
    required this.colorHex,
    required this.total,
  });

  final String playerName;
  final String teamId;
  final String teamName;
  final String colorHex;
  final int total;

  Color get color => colorFromHex(colorHex);

  factory StatLine.fromJson(Map<String, dynamic> j) => StatLine(
        playerName: (j['playerName'] ?? '').toString(),
        teamId: j['teamId'].toString(),
        teamName: (j['teamName'] ?? '').toString(),
        colorHex: (j['colorHex'] ?? '#888888').toString(),
        total: (j['total'] as num?)?.toInt() ?? 0,
      );
}

class TournamentStats {
  const TournamentStats({
    required this.scorers,
    required this.assists,
    required this.yellowCards,
    required this.redCards,
  });

  final List<StatLine> scorers;
  final List<StatLine> assists;
  final List<StatLine> yellowCards;
  final List<StatLine> redCards;

  bool get isEmpty =>
      scorers.isEmpty && assists.isEmpty && yellowCards.isEmpty && redCards.isEmpty;

  factory TournamentStats.fromJson(Map<String, dynamic> j) {
    List<StatLine> lines(String key) => ((j[key] as List?) ?? const [])
        .map((e) => StatLine.fromJson(Map<String, dynamic>.from(e as Map)))
        .toList();
    return TournamentStats(
      scorers: lines('scorers'),
      assists: lines('assists'),
      yellowCards: lines('yellowCards'),
      redCards: lines('redCards'),
    );
  }
}

/// Ronda de eliminatórias para desenhar o quadro.
/// Um confronto no quadro: 1 jogo, ou 2 (ida e volta) numa só caixa.
class BracketTie {
  const BracketTie(this.games);

  final List<Game> games;

  bool get isTwoLegs => games.length > 1;
  Game get first => games.first;

  /// Golos de uma equipa em cada jogo, pela ordem ida, volta (null = ainda sem resultado).
  /// [home] é a equipa que joga em casa na ida.
  List<int?> goalsOf({required bool home}) => [
        for (final g in games)
          g.hasScore
              ? ((g.home.id == first.home.id) == home ? g.homeGoals : g.awayGoals)
              : null,
      ];
}

class BracketRound {
  const BracketRound({required this.number, required this.label, required this.games});

  final int number;
  final String label;
  final List<Game> games;

  /// Os jogos agrupados em confrontos: ida e volta do mesmo confronto ficam juntos.
  List<BracketTie> get ties {
    final result = <BracketTie>[];
    final byTie = <int, List<Game>>{};
    for (final g in games) {
      final t = g.tieNumber;
      if (g.leg == 0 || t == null) {
        result.add(BracketTie([g]));
      } else if (byTie.containsKey(t)) {
        byTie[t]!.add(g);
      } else {
        final list = [g];
        byTie[t] = list;
        result.add(BracketTie(list));
      }
    }
    for (final t in result) {
      t.games.sort((a, b) => a.leg.compareTo(b.leg));
    }
    return result;
  }
}

/// Agrupa os jogos de eliminatórias por ronda (a final fica na última coluna).
/// O jogo do 3.º/4.º lugar sai à parte, em [thirdPlace].
class Bracket {
  const Bracket({required this.rounds, required this.thirdPlace});

  final List<BracketRound> rounds;
  final List<Game> thirdPlace;

  bool get isEmpty => rounds.isEmpty && thirdPlace.isEmpty;

  factory Bracket.fromGames(List<Game> games) {
    final knockout = games.where((g) => g.stage == 'round').toList();
    final byRound = <int, List<Game>>{};
    for (final g in knockout) {
      byRound.putIfAbsent(g.roundNumber, () => []).add(g);
    }
    final numbers = byRound.keys.toList()..sort();
    final rounds = [
      for (final n in numbers)
        BracketRound(
          number: n,
          label: byRound[n]!.first.roundLabel ?? 'Ronda $n',
          games: (byRound[n]!..sort((a, b) => a.matchNumber.compareTo(b.matchNumber))),
        ),
    ];
    final third = games.where((g) => g.stage == 'third_place').toList()
      ..sort((a, b) => a.matchNumber.compareTo(b.matchNumber));
    return Bracket(rounds: rounds, thirdPlace: third);
  }
}

/// Próximo jogo do torneio e próximo jogo do utilizador (null = não há / não joga neste torneio).
class NextGames {
  const NextGames({this.next, this.mine});

  final Game? next;
  final Game? mine;

  bool get isEmpty => next == null && mine == null;

  /// O próximo jogo do utilizador já é o próximo do torneio: mostra-se só um cartão ("o teu e o próximo").
  bool get sameGame => next != null && mine != null && next!.id == mine!.id;

  factory NextGames.fromJson(Map<String, dynamic> j) {
    Game? one(Object? v) => v is Map ? Game.fromJson(Map<String, dynamic>.from(v)) : null;
    return NextGames(next: one(j['next']), mine: one(j['mine']));
  }
}
