namespace SedraPetrol.Api.Services;

/// <summary>
/// Full nationality list for the NATIONALITY lookup (UAT-12-01). Codes are ISO 3166-1 alpha-2.
/// UAE and the GCC first, then A–Z by English name, "Other" last. The seeder adds any missing code on start-up
/// and keeps this order; values already in the database (and their ids) are kept.
/// </summary>
public static class Nationalities
{
    public static readonly (string Code, string En, string Ar)[] All =
    {
        ("AE", "Emirati", "إماراتي"), ("SA", "Saudi", "سعودي"), ("KW", "Kuwaiti", "كويتي"), ("QA", "Qatari", "قطري"),
        ("BH", "Bahraini", "بحريني"), ("OM", "Omani", "عماني"),
        ("AF", "Afghan", "أفغاني"), ("AL", "Albanian", "ألباني"), ("DZ", "Algerian", "جزائري"), ("AD", "Andorran", "أندوري"),
        ("AO", "Angolan", "أنغولي"), ("AG", "Antiguan", "أنتيغي"), ("AR", "Argentine", "أرجنتيني"), ("AM", "Armenian", "أرميني"),
        ("AU", "Australian", "أسترالي"), ("AT", "Austrian", "نمساوي"), ("AZ", "Azerbaijani", "أذربيجاني"), ("BS", "Bahamian", "باهامي"),
        ("BD", "Bangladeshi", "بنغلاديشي"), ("BB", "Barbadian", "بربادوسي"), ("BY", "Belarusian", "بيلاروسي"), ("BE", "Belgian", "بلجيكي"),
        ("BZ", "Belizean", "بليزي"), ("BJ", "Beninese", "بنيني"), ("BT", "Bhutanese", "بوتاني"), ("BO", "Bolivian", "بوليفي"),
        ("BA", "Bosnian", "بوسني"), ("BW", "Botswanan", "بوتسواني"), ("BR", "Brazilian", "برازيلي"), ("GB", "British", "بريطاني"),
        ("BN", "Bruneian", "بروناوي"), ("BG", "Bulgarian", "بلغاري"), ("BF", "Burkinabe", "بوركيني"), ("BI", "Burundian", "بوروندي"),
        ("KH", "Cambodian", "كمبودي"), ("CM", "Cameroonian", "كاميروني"), ("CA", "Canadian", "كندي"), ("CV", "Cape Verdean", "رأس أخضري"),
        ("CF", "Central African", "أفريقي أوسطي"), ("TD", "Chadian", "تشادي"), ("CL", "Chilean", "تشيلي"), ("CN", "Chinese", "صيني"),
        ("CO", "Colombian", "كولومبي"), ("KM", "Comorian", "قمري"), ("CG", "Congolese (Congo)", "كونغولي"), ("CD", "Congolese (DR Congo)", "كونغولي (الكونغو الديمقراطية)"),
        ("CR", "Costa Rican", "كوستاريكي"), ("CI", "Ivorian", "إيفواري"), ("HR", "Croatian", "كرواتي"), ("CU", "Cuban", "كوبي"),
        ("CY", "Cypriot", "قبرصي"), ("CZ", "Czech", "تشيكي"), ("DK", "Danish", "دنماركي"), ("DJ", "Djiboutian", "جيبوتي"),
        ("DM", "Dominican (Dominica)", "دومينيكي"), ("DO", "Dominican (Republic)", "دومينيكاني"), ("NL", "Dutch", "هولندي"), ("TL", "East Timorese", "تيموري"),
        ("EC", "Ecuadorian", "إكوادوري"), ("EG", "Egyptian", "مصري"), ("SV", "Salvadoran", "سلفادوري"), ("GQ", "Equatorial Guinean", "غيني استوائي"),
        ("ER", "Eritrean", "إريتري"), ("EE", "Estonian", "إستوني"), ("SZ", "Swazi", "إسواتيني"), ("ET", "Ethiopian", "إثيوبي"),
        ("FJ", "Fijian", "فيجي"), ("PH", "Filipino", "فلبيني"), ("FI", "Finnish", "فنلندي"), ("FR", "French", "فرنسي"),
        ("GA", "Gabonese", "غابوني"), ("GM", "Gambian", "غامبي"), ("GE", "Georgian", "جورجي"), ("DE", "German", "ألماني"),
        ("GH", "Ghanaian", "غاني"), ("GR", "Greek", "يوناني"), ("GD", "Grenadian", "غرينادي"), ("GT", "Guatemalan", "غواتيمالي"),
        ("GN", "Guinean", "غيني"), ("GW", "Bissau-Guinean", "غيني بيساوي"), ("GY", "Guyanese", "غوياني"), ("HT", "Haitian", "هايتي"),
        ("HN", "Honduran", "هندوراسي"), ("HK", "Hong Konger", "هونغ كونغي"), ("HU", "Hungarian", "مجري"), ("IS", "Icelandic", "آيسلندي"),
        ("IN", "Indian", "هندي"), ("ID", "Indonesian", "إندونيسي"), ("IR", "Iranian", "إيراني"), ("IQ", "Iraqi", "عراقي"),
        ("IE", "Irish", "أيرلندي"), ("IT", "Italian", "إيطالي"), ("JM", "Jamaican", "جامايكي"), ("JP", "Japanese", "ياباني"),
        ("JO", "Jordanian", "أردني"), ("KZ", "Kazakh", "كازاخستاني"), ("KE", "Kenyan", "كيني"), ("KI", "I-Kiribati", "كيريباتي"),
        ("XK", "Kosovar", "كوسوفي"), ("KG", "Kyrgyz", "قيرغيزي"), ("LA", "Lao", "لاوسي"), ("LV", "Latvian", "لاتفي"),
        ("LB", "Lebanese", "لبناني"), ("LS", "Basotho", "ليسوتي"), ("LR", "Liberian", "ليبيري"), ("LY", "Libyan", "ليبي"),
        ("LI", "Liechtensteiner", "ليختنشتايني"), ("LT", "Lithuanian", "ليتواني"), ("LU", "Luxembourgish", "لوكسمبورغي"), ("MO", "Macanese", "ماكاوي"),
        ("MG", "Malagasy", "مدغشقري"), ("MW", "Malawian", "مالاوي"), ("MY", "Malaysian", "ماليزي"), ("MV", "Maldivian", "مالديفي"),
        ("ML", "Malian", "مالي"), ("MT", "Maltese", "مالطي"), ("MH", "Marshallese", "مارشالي"), ("MR", "Mauritanian", "موريتاني"),
        ("MU", "Mauritian", "موريشيوسي"), ("MX", "Mexican", "مكسيكي"), ("FM", "Micronesian", "ميكرونيزي"), ("MD", "Moldovan", "مولدوفي"),
        ("MC", "Monegasque", "موناكي"), ("MN", "Mongolian", "منغولي"), ("ME", "Montenegrin", "جبل أسودي"), ("MA", "Moroccan", "مغربي"),
        ("MZ", "Mozambican", "موزمبيقي"), ("MM", "Myanmar", "ميانماري"), ("NA", "Namibian", "ناميبي"), ("NR", "Nauruan", "ناوروي"),
        ("NP", "Nepali", "نيبالي"), ("NZ", "New Zealander", "نيوزيلندي"), ("NI", "Nicaraguan", "نيكاراغوي"), ("NE", "Nigerien", "نيجري"),
        ("NG", "Nigerian", "نيجيري"), ("KP", "North Korean", "كوري شمالي"), ("MK", "North Macedonian", "مقدوني"), ("NO", "Norwegian", "نرويجي"),
        ("PK", "Pakistani", "باكستاني"), ("PW", "Palauan", "بالاوي"), ("PS", "Palestinian", "فلسطيني"), ("PA", "Panamanian", "بنمي"),
        ("PG", "Papua New Guinean", "بابوا غيني"), ("PY", "Paraguayan", "باراغواي"), ("PE", "Peruvian", "بيروفي"), ("PL", "Polish", "بولندي"),
        ("PT", "Portuguese", "برتغالي"), ("RO", "Romanian", "روماني"), ("RU", "Russian", "روسي"), ("RW", "Rwandan", "رواندي"),
        ("KN", "Kittitian", "سانت كيتسي"), ("LC", "Saint Lucian", "سانت لوسي"), ("VC", "Vincentian", "سانت فنسنتي"), ("WS", "Samoan", "ساموي"),
        ("SM", "Sammarinese", "سان ماريني"), ("ST", "Sao Tomean", "ساوتومي"), ("SN", "Senegalese", "سنغالي"), ("RS", "Serbian", "صربي"),
        ("SC", "Seychellois", "سيشيلي"), ("SL", "Sierra Leonean", "سيراليوني"), ("SG", "Singaporean", "سنغافوري"), ("SK", "Slovak", "سلوفاكي"),
        ("SI", "Slovenian", "سلوفيني"), ("SB", "Solomon Islander", "سليماني"), ("SO", "Somali", "صومالي"), ("ZA", "South African", "جنوب أفريقي"),
        ("KR", "South Korean", "كوري جنوبي"), ("SS", "South Sudanese", "جنوب سوداني"), ("ES", "Spanish", "إسباني"), ("LK", "Sri Lankan", "سريلانكي"),
        ("SD", "Sudanese", "سوداني"), ("SR", "Surinamese", "سورينامي"), ("SE", "Swedish", "سويدي"), ("CH", "Swiss", "سويسري"),
        ("SY", "Syrian", "سوري"), ("TW", "Taiwanese", "تايواني"), ("TJ", "Tajik", "طاجيكي"), ("TZ", "Tanzanian", "تنزاني"),
        ("TH", "Thai", "تايلندي"), ("TG", "Togolese", "توغولي"), ("TO", "Tongan", "تونغي"), ("TT", "Trinidadian", "ترينيدادي"),
        ("TN", "Tunisian", "تونسي"), ("TR", "Turkish", "تركي"), ("TM", "Turkmen", "تركماني"), ("TV", "Tuvaluan", "توفالي"),
        ("UG", "Ugandan", "أوغندي"), ("UA", "Ukrainian", "أوكراني"), ("UY", "Uruguayan", "أوروغواياني"), ("US", "American", "أمريكي"),
        ("UZ", "Uzbek", "أوزبكي"), ("VU", "Ni-Vanuatu", "فانواتي"), ("VA", "Vatican", "فاتيكاني"), ("VE", "Venezuelan", "فنزويلي"),
        ("VN", "Vietnamese", "فيتنامي"), ("YE", "Yemeni", "يمني"), ("ZM", "Zambian", "زامبي"), ("ZW", "Zimbabwean", "زيمبابوي"),
        ("OTHER", "Other", "أخرى"),
    };
}
