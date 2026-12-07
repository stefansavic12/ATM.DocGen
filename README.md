# ATM.DocGen — DOC-01B.2

## Svrha i obuhvat

Ovaj lokalni probni projekat renderuje Scriban šablon `packing-list/v1` za sr-Latn-RS kroz CLI i interni ASP.NET Core endpoint `POST /api/documents/render`. API vraća PDF samo kada Gotenberg uspešno završi konverziju.

Izvorni šabloni su u `Templates`, ručni HTTP primeri u `examples/http`, a početni statički primer i njegov logo u `examples/smoke`. Logo se pri build-u i publish-u kopira u izlaz aplikacije kao `assets/atm-logo.svg`. Lokalni generisani rezultati ostaju u `output`, koji Git ignoriše osim `output/.gitkeep`.

## Model za štampu

- `PackingListPrintModel` sadrži `Header`, 24 `PalletRows`, `Packaging` i `Weights`.
- `Header` obuhvata broj i datum dokumenta, radni nalog, pošiljaoca, primaoca i mesto isporuke.
- `PalletRow` sadrži kolone palete, reda, artikla, količine, JM, LOT-a i neto/bruto težine.
- `PackagingDetails` i `WeightTotals` sadrže završne vrednosti koje renderer prikazuje direktno iz modela.
- Zajednički `DocumentHtmlRenderer` učitava Scriban šablon i lokalne resurse za CLI i API.
- Scriban šablon je u `Templates/packing-list/v1.html`; koren se podešava kroz `TemplatesRoot`.
- `GotenbergBaseUrl` i `GotenbergTimeoutSeconds` podešavaju se u `src/Atm.DocGen.Renderer/appsettings.json` ili odgovarajućim promenljivama okruženja.

## CLI renderovanje

Postojeća CLI komanda ostaje:
```powershell
dotnet run --project src\Atm.DocGen.Renderer\Atm.DocGen.Renderer.csproj -- --templates-root Templates --output output\packing-list-v1.html
```

## Pokretanje API-ja

Pokretanje na loopback adresi:
```powershell
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
$env:DocGen__ServiceKey = "<service-key>"
dotnet run --project src\Atm.DocGen.Renderer\Atm.DocGen.Renderer.csproj -- --api
```

API zahteva konfiguracioni ključ `DocGen:ServiceKey` (promenljiva `DocGen__ServiceKey`). Sve render, arhivske i Word uvozne rute zahtevaju jedan HTTP header `X-DocGen-Service-Key` sa istom vrednošću; nedostajući ili pogrešan ključ vraća 401. Ako ključ nije podešen, API se ne pokreće; lokalni CLI ne zahteva ključ. Koristiti nasumičan, dug servisni ključ bez razmaka, koji se isporučuje putem bezbednog mehanizma za tajne, ne unositi ga u repozitorijum niti u logove. Primeri sadrže samo placeholder koji treba zameniti lokalno.

Servisni ključ se prenosi u headeru: van lokalne probe koristiti TLS i ograničiti pristup na pouzdane servise i mrežu. Razvojni OpenAPI dokument nije zaštićen ovim pravilom.

OpenAPI dokument je dostupan na `/openapi/v1.json` u Development okruženju. Primer zahteva je u `examples/http/render-packing-list-v1.http`.

Gotenberg dobija multipart polja `files`: HTML pod imenom `index.html`, kao i lokalne resurse, uključujući `assets/atm-logo.svg`. Gotenberg uklanja direktorijume iz imena učitanih fajlova, pa HTML za PDF koristi `atm-logo.svg`; CLI HTML i dalje koristi `assets/atm-logo.svg` uz kopirani resurs. API ne prihvata putanju šablona niti Gotenberg adresu od klijenta.

## Interno PDF skladište

Skladištenje je opciono i ne utiče na postojeće renderovanje. Za interne pozive podesite, na primer:

```json
{
  "DocGen": {
    "Storage": {
      "DocumentsRoot": "D:\\ATM_Documents"
    }
  }
}
```

Može se koristiti i promenljiva okruženja `DocGen__Storage__DocumentsRoot`. Relativna putanja tumači se u odnosu na koren repozitorijuma, odnosno direktorijum aplikacije ako repozitorijum nije dostupan. Nepodešeno skladište prijavljuje grešku tek pri pokušaju upisa ili čitanja.

Interni `IDocumentStore` prihvata tip dokumenta, neprazan GUID arhivskog zapisa i već generisane PDF bajtove. Vraća relativni ključ oblika `packing-list\<guid>.pdf`, koji se koristi za čitanje. Tip je bezbedan segment od malih ASCII slova, cifara i crtica. Upis koristi privremeni fajl i atomsko preimenovanje u istom direktorijumu; isti sadržaj je idempotentan, a drugačiji sadržaj pod istim ključem vraća konflikt bez prepisivanja. Root mora biti na lokalnom ili drugom fajl sistemu koji podržava atomsko preimenovanje i dostupan za upis samo pouzdanom servisu. Skladište odbija simboličke veze u root-u, direktorijumu tipa i ciljnom fajlu.

Interni API podržava `POST /api/documents/archive/{documentType}/{archiveId}` sa telom `application/pdf`; uspeh vraća `200` i JSON `{"key":"packing-list\\<guid>.pdf"}`. Ponovljeni identičan upis vraća isti ključ, dok različit PDF vraća `409 ProblemDetails`. `GET` na istoj putanji vraća `application/pdf` ili `404 ProblemDetails`. Neispravan tip, ID ili PDF vraća `400`, pogrešan Content-Type `415`, a nepodešen `DocGen:Storage:DocumentsRoot` vraća `503 ProblemDetails`. Primeri poziva su u `examples/http/archive-document.http`.

Rute koriste isti servisni ključ kao render endpoint. Nema automatskog arhiviranja pri renderovanju.

Fokusirana provera, iz korena repozitorijuma:

```powershell
dotnet run --project tests\StorageCheck\StorageCheck.csproj
```

Fokusirana HTTP provera servisnog ključa za sve tri operacije, sa simuliranim rendererom i sintetičkim PDF-ovima:

```powershell
dotnet build src\Atm.DocGen.Renderer\Atm.DocGen.Renderer.csproj --artifacts-path output\archive-http-build
powershell -NoProfile -ExecutionPolicy Bypass -File tests\ArchiveHttpCheck.ps1
```

## Uvoz Word obrasca u HTML nacrt

Interni `POST /api/documents/word-import` prima `multipart/form-data` sa tačno jednim poljem `file`, ekstenzijom `.docx` i MIME tipom `application/vnd.openxmlformats-officedocument.wordprocessingml.document`. Vraća `200` i JSON `{"html":"<!doctype html>...","warnings":["..."]}`; upozorenja su Mammoth poruke. Neispravan dokument ili polje vraća 400, nedostajući ključ 401, pogrešan tip zahteva 415, a zahtev preko server limita 413. Primer je u `examples/http/word-import.http`.

Limit fajla je `DocGen:WordImport:MaxFileSizeBytes` (podrazumevano 52428800 bajtova), uz dodatnih 64 KiB za multipart zahtev. Usaglasiti ga sa Engine `Storage:MaxAttachmentSizeBytes` i limitima posrednika. Uvoz koristi istu Mammoth konverziju i HTML omotač kao CLI, bez validacije oznaka, objave, baze ili arhive. Spoljni relativni resursi se ne učitavaju iz otpremljenog dokumenta.

Zaseban CLI koristi Mammoth za uvoz `.docx` dokumenta. Iz korena repozitorijuma:

```powershell
dotnet run --project src\Atm.DocGen.WordImporter\Atm.DocGen.WordImporter.csproj -- "putanja\obrazac.docx" "output\word-imports\obrazac.html"
```

Obe putanje su obavezne; relativne putanje su u odnosu na trenutni direktorijum. Izlaz mora biti unutar `output`, izvan odobrenih `Templates`, i ne sme već postojati. Simboličke veze i junction tačke u izlaznoj putanji nisu dozvoljene. Mammoth ugrađuje slike u HTML i prijavljuje upozorenja na standardnom izlazu za greške. Bez opcione provere oznake ostaju tekst i ne dodaju se Scriban petlje. Konverzija čuva sadržaj, ali ne garantuje isti raspored kao Word.

Opciono proverite oznake za `packing-list/v1`:

```powershell
dotnet run --project src\Atm.DocGen.WordImporter\Atm.DocGen.WordImporter.csproj -- "putanja\obrazac.docx" "output\word-imports\nacrt.html" --validate packing-list/v1
```

Provera prepoznaje jednostavne nazive u tekstu, bez izvršavanja izraza. Putanje `header.*`, `packaging.*` i `weights.*` odnose se na polja modela (npr. `{{ header.document_number }}`); `item.*` označava polja reda palete iz postojećeg šablona. Relativne oznake van reda koji se ponavlja samo se proveravaju, ne pretvaraju se u izraze postojećeg šablona. Nepoznate, složene ili nezatvorene oznake prijavljuju grešku i neuspešan izlazni kod, ali se nacrt čuva.

Uz opciju `--validate packing-list/v1`, oznaka `[[repeat:palletRows]]` u ćeliji jednog reda tabele zamenjuje se fiksnom petljom `for item in model.pallet_rows`. U tom redu dozvoljena su samo polja `item.*` iz modela palete, na primer `{{ item.pallet_code }}`. Oznaka podeljena formatiranjem se prepoznaje; podeljena oznaka polja spaja se kako bi Scriban mogao da je pročita. Više oznaka, oznaka van ćelije tabele, nepoznato polje, ugnježdena tabela ili izraz u atributu reda prijavljuju grešku i ostavljaju neizmenjen nacrt. Dokument bez oznake obrađuje se kao ranije. Generisani nacrt nije objavljen šablon; polja u njemu ostaju korisnički uneti izrazi bez automatskog HTML kodiranja i moraju se pregledati pre daljeg korišćenja.

Za zaseban lokalni HTML pregled prosledite JSON sa samim `data` objektom iz `examples/http/render-packing-list-v1.http` (bez omotača zahteva):

```powershell
dotnet run --project src\Atm.DocGen.WordImporter -- "obrazac.docx" "output\nacrt.html" --validate packing-list/v1 --preview-data "podaci.json" --preview-output "output\pregled.html"
```

Obe HTML putanje moraju biti različite, unutar `output`, i ne smeju već postojati. JSON mora sadržati sva polja tipiziranog `PackingListPrintModel`, uključujući `isLastRow` na svakom redu. Nacrt se čuva pre čitanja JSON-a; pri neuspešnoj proveri, nevažećem JSON-u ili grešci renderovanja pregled se ne pravi. U pregledu se vrednosti HTML-kodiraju; `item.*` mora biti u označenom ponavljajućem redu. Oznake u HTML atributima ili komentarima nisu podržane za pregled. Nije potrebna PDF konverzija.

Mammoth ne sanitizuje sadržaj (na primer linkove): ne ubacivati nacrt direktno u pouzdanu DOM stranicu. Za pregled ga prethodno sanitizovati ili prikazati u izolovanom sandbox okruženju bez izvršavanja skripti i pristupa privilegijama aplikacije.

Ponovljiva fokusirana provera sa sintetičkim DOCX-om:

```powershell
dotnet build src\Atm.DocGen.WordImporter\Atm.DocGen.WordImporter.csproj
.\tests\word-import-check.ps1
```

HTTP provera koristi sintetičke fajlove nastale prethodnom CLI proverom:

```powershell
dotnet build src\Atm.DocGen.Renderer\Atm.DocGen.Renderer.csproj
.\tests\word-import-http-check.ps1 -InputDocx <putanja-do-synthetic.docx> -CliHtml <putanja-do-synthetic.html>
```

Provera ponavljajućeg reda koristi isti izvorni Scriban renderer sa dva sintetička identifikatora palete:

```powershell
dotnet build src\Atm.DocGen.WordImporter\Atm.DocGen.WordImporter.csproj
.\tests\repeat-row-check.ps1
```

Provera HTML pregleda:

```powershell
dotnet build src\Atm.DocGen.WordImporter\Atm.DocGen.WordImporter.csproj
.\tests\preview-check.ps1
```

## Provera i ograničenja

- CLI proverava 24 reda, prepoznatljiv poslednji red, srpska slova, HTML kodiranje znaka `&` i usaglašenost neto/bruto zbirova sa modelom.
- Endpoint validira obavezna polja modela; nepoznat šablon vraća 404, nevažeći zahtev 400, a greške Gotenberg-a vraćaju ProblemDetails.
- Referentni PDF je dostupan u `C:\Users\12sav\Downloads\ATM_Packing_List_Referentni_Obrasci.pdf`; vizuelni PDF pregled se radi tek kada je Gotenberg dostupan.
