---
description: Wznów pracę nad projektem (git, HANDOFF, weryfikacja stanu, plan następnego kroku)
---

Kontynuujemy pracę nad tym projektem.

1. git status: jeśli są niezacommitowane zmiany, zatrzymaj się i zapytaj, co z nimi zrobić. Nic nie usuwaj ani nie stashuj sam.
2. git fetch --all --prune (wszystkie remote'y, np. GitHub i axiome). Ustal gałąź roboczą: pole branch w docs/HANDOFF.md (najpierw na bieżącej gałęzi, a jeśli nieaktualne, na najnowszej origin/phase-*); jeśli projekt nie ma HANDOFF, gałąź z CLAUDE.md projektu albo ostatnia gałąź w łańcuchu otwartych PR (gh pr list). Przełącz się na nią.
   - Jeśli jest więcej niż jeden remote: dla gałęzi roboczej i dla main porównaj wersję lokalną z `<remote>/<gałąź>` każdego remote'a (`git rev-parse`, `git log --oneline A..B`). Jeśli któryś remote jest przed lokalną, pokaż te commity i skąd pochodzą, potem zaciągnij z tego remote'a (`git pull <remote> <gałąź>`, tylko fast-forward). Jeśli remote'y się rozjechały (każdy ma commity, których nie ma drugi), zatrzymaj się i zapytaj. Nic nie scalaj ani nie nadpisuj sam.
   - Jeśli jest tylko origin: git pull.
   Przy konflikcie zatrzymaj się.
3. Przeczytaj CLAUDE.md i docs/HANDOFF.md, a w razie potrzeby bieżącą fazę w docs/PLAN.md (lub docs/ROADMAP.md, jeśli projekt go używa).
4. Sprawdź, czy HANDOFF zgadza się z kodem: git log -5, testy. Ostatni commit "WIP:" albo czerwone testy oznaczają, że najpierw trzeba naprawić stan.
5. Propozycje (tylko jeśli istnieją): `git branch -r --list "origin/proposal/*"`. Jeśli lista jest pusta, pomiń ten krok bez komentarza. Jeśli nie, w każdej gałęzi przejrzyj pliki `docs/proposals/*.md` (`git show origin/proposal/<temat>:<plik>`, bez przełączania się) i odczytaj ich `status:`. Niczego z nich nie wdrażaj bez mojego "ok".
6. Zanim napiszesz kod, podaj mi w kilku punktach:
   - gałąź i status fazy,
   - co zostało zrobione ostatnio,
   - proponowany następny krok,
   - blokery wymagające mnie (sprzęt, decyzje, testy ręczne),
   - propozycje (tylko jeśli krok 5 coś znalazł): `ready` to gotowe do wdrożenia (gałąź, plik, tytuł, czy pasuje do bieżącej fazy), `draft` to szkice, tylko do wiadomości.
   Potem czekaj na moje "ok".
7. Wdrożenie propozycji: przerób ją na dane gry według zasad projektu i ustaw jej `status: implemented`. Nie mergeuj gałęzi proposal/*. Gotowy plik propozycji przenieś na gałąź roboczą (`git checkout origin/proposal/<temat> -- <plik>`).
8. Dalej pracuj według zasad z CLAUDE.md: małe kroki, po każdym testy, aktualizacja HANDOFF i commit, push na gałąź roboczą, nigdy na main. Jeśli CLAUDE.md albo pamięć projektu mówi, że commity i pushe robię sam (Dominik), nie commituj ani nie pushuj: przygotuj staging i podaj mi komendy.

$ARGUMENTS
