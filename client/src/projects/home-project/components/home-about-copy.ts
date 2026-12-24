// Текст и картинки блока «Что умеет сайт» на главной. Источник — хэндофф
// `!design_handoff/design_handoff_home_about_block2/…/copy.json`; формулировки согласованы
// с Владом — не переписывать и не сокращать. Слова YouTube, Google Photos, My media, Poster,
// Video, Season best остаются латиницей во всех языках: так называются кнопки на сайте.
//
// Почему объектом, а не markdown в `src/content`: это не связная справка, а подписи вёрстки
// (заголовок, пять пар «название + текст», чипы) — каждая строка ложится в свой элемент.

export type AboutLang = 'en' | 'ru' | 'he';

export interface AboutItem {
  title: string;
  body: string;
}

export interface AboutCopy {
  eyebrow: string;
  title: string;
  lead: string;
  /** Четыре шага и пятый пункт «My media» — в порядке показа. */
  items: AboutItem[];
  sign: string;
  also: string;
  chips: string[];
}

export const ABOUT_LANGS: { key: AboutLang; label: string }[] = [
  { key: 'en', label: 'EN' },
  { key: 'ru', label: 'RU' },
  { key: 'he', label: 'עב' },
];

export const ABOUT_DEFAULT_ACTIVE = 2; // индекс: третий пункт, обложка YouTube

/** Картинка пункта: одна и та же идёт в миниатюру и в большое превью. Общие для всех языков и тем. */
export const ABOUT_IMAGES: { src: string; alt: string; width: number; height: number }[] = [
  {
    src: '/images/home/add-video-steps.png',
    alt: 'Three actions: press Video in the results table, press the add button on a swim row, paste a link',
    width: 1000,
    height: 640,
  },
  {
    src: '/images/home/result-row-video.png',
    alt: 'A swim result row with a video icon',
    width: 470,
    height: 228,
  },
  {
    src: '/images/home/cover.jpg',
    alt: 'Example of a YouTube cover made by SwimHub',
    width: 1478,
    height: 830,
  },
  {
    src: '/images/home/poster.jpg',
    alt: 'Example of a results poster made by SwimHub',
    width: 1000,
    height: 1414,
  },
  {
    src: '/images/home/my-media.png',
    alt: 'My media screen with the Poster and YouTube cover buttons',
    width: 1200,
    height: 847,
  },
];

export const ABOUT_COPY: Record<AboutLang, AboutCopy> = {
  en: {
    eyebrow: 'More than results',
    title: 'Every swim deserves its video.',
    lead: "Results, season bests, swimmer and club pages, records: it's all here. But I built SwimHub for one more thing. I'm a swim parent, and I wanted every video to sit right next to its result.",
    items: [
      {
        title: 'Paste a link',
        body: 'Press Video in the results table, then the add button on the swim, and paste a link from YouTube or Google Photos. For parents and coaches.',
      },
      {
        title: 'Video meets result',
        body: 'Each video stays attached to its swim. No more digging through chats and albums.',
      },
      {
        title: 'A YouTube cover, instantly',
        body: 'SwimHub makes a cover with the name, the event and the time, so the video looks as good as the swim.',
      },
      {
        title: 'A results poster',
        body: "All of a swimmer's results from one competition on a single poster. Add the swimmer's photo to the poster or the cover.",
      },
      {
        title: 'My media',
        body: 'After sign-in, all of this lives in My media. The Poster and YouTube cover buttons are right there.',
      },
    ],
    sign: 'Vladimir, swim parent and creator of SwimHub',
    also: 'Also on SwimHub',
    chips: ['Results', 'Season best', 'Swimmers', 'Clubs', 'Records'],
  },
  ru: {
    eyebrow: 'Больше, чем результаты',
    title: 'У каждого заплыва должно быть своё видео.',
    lead: 'Результаты, season best, страницы пловцов и клубов, рекорды: всё это здесь есть. Но сайт я писал ради ещё одной вещи. Я сам родитель пловца и хотел, чтобы каждое видео лежало рядом с результатом.',
    items: [
      {
        title: 'Вставьте ссылку',
        body: 'Нажмите Video в таблице результатов, затем кнопку добавления у заплыва и вставьте ссылку с YouTube или Google Фото. Для родителей и тренеров.',
      },
      {
        title: 'Видео рядом с результатом',
        body: 'Каждое видео привязано к своему заплыву. Не нужно искать по чатам и альбомам.',
      },
      {
        title: 'Обложка для YouTube сразу',
        body: 'Сайт сам делает обложку с именем, дистанцией и временем. Видео выглядит так же красиво, как заплыв.',
      },
      {
        title: 'Постер с результатами',
        body: 'Все результаты пловца на соревновании на одном постере. На постер и на обложку можно добавить фото пловца.',
      },
      {
        title: 'My media',
        body: 'После входа всё это лежит в My media. Кнопки Poster и YouTube cover находятся там же.',
      },
    ],
    sign: 'Владимир, родитель пловца и автор SwimHub',
    also: 'Ещё на SwimHub',
    chips: ['Результаты', 'Season best', 'Пловцы', 'Клубы', 'Рекорды'],
  },
  he: {
    eyebrow: 'יותר מתוצאות',
    title: 'לכל משחה מגיע הסרטון שלו.',
    lead: 'תוצאות, שיאי עונה, עמודי שחיינים ומועדונים, שיאים: הכול כאן. אבל את SwimHub בניתי בשביל עוד דבר אחד. אני בעצמי הורה לשחיין, ורציתי שכל סרטון יופיע ממש ליד התוצאה שלו.',
    items: [
      {
        title: 'מדביקים קישור',
        body: 'לוחצים על Video בטבלת התוצאות, אחר כך על כפתור ההוספה ליד המשחה, ומדביקים קישור מ-YouTube או מ-Google Photos. להורים ולמאמנים.',
      },
      {
        title: 'הסרטון ליד התוצאה',
        body: 'כל סרטון נשאר מחובר למשחה שלו. בלי לחפש בקבוצות ובאלבומים.',
      },
      {
        title: 'תמונת שער ל-YouTube, מיד',
        body: 'האתר מכין תמונת שער עם השם, המשחה והזמן, כדי שהסרטון ייראה טוב כמו המשחה.',
      },
      {
        title: 'פוסטר תוצאות',
        body: 'כל התוצאות של השחיין בתחרות בפוסטר אחד. אפשר להוסיף תמונה של השחיין לפוסטר או לתמונת השער.',
      },
      {
        title: 'My media',
        body: 'אחרי ההתחברות הכול נמצא ב-My media. גם הכפתורים Poster ו-YouTube cover נמצאים שם.',
      },
    ],
    sign: 'ולדימיר, הורה לשחיין ויוצר SwimHub',
    also: 'עוד ב-SwimHub',
    chips: ['תוצאות', 'שיאי עונה', 'שחיינים', 'מועדונים', 'שיאים'],
  },
};
