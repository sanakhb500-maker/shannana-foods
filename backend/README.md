# Shannana Foods — Backend

Express 5 + Prisma 7 + PostgreSQL (ES Modules، بدون TypeScript في كودنا).

## المتطلبات
- Node.js 22.18 أو أحدث (عندك v24 ✔)
- PostgreSQL يعمل على المنفذ 5432

## التشغيل لأول مرة
```bash
# 1) أنشئ قاعدة البيانات (مرة واحدة)
psql -U postgres -c "CREATE DATABASE shannana_foods ENCODING 'UTF8' TEMPLATE template0;"

# 2) من داخل مجلد backend/
npm install

# 3) عدّل .env: ضع كلمة مرور PostgreSQL مكان YOUR_PASSWORD

# 4) اختبر الاتصال ثم شغّل الخادم
npm run db:check
npm run dev
```
ثم افتح: http://localhost:3000/api/health

## الأوامر
| الأمر | الوظيفة |
|---|---|
| `npm run dev` | تشغيل مع إعادة تشغيل تلقائية (يولّد Prisma Client أولًا) |
| `npm start` | تشغيل عادي (للإنتاج) |
| `npm run db:check` | اختبار اتصال Prisma بـ PostgreSQL |
| `npm run db:generate` | توليد Prisma Client يدويًا |
| `npm run db:validate` | التحقق من schema.prisma |
| `npm run db:migrate` | تطبيق migrations على قاعدة التطوير (`prisma migrate dev`) |
| `npm run db:migrate:deploy` | تطبيق migrations في الإنتاج (بدون توليد جديدة) |
| `npm run db:status` | حالة migrations (مطبَّقة / معلّقة) |
| `npm run db:verify` | فحص الجداول وenums وFK وCHECK وindexes مقابل المعتمد |
| `npm run db:drift` | يقارن القاعدة بـ schema.prisma (خروج 0 = مطابقة تامة) |
| `npm test` | اختبارات node:test على PostgreSQL حقيقية (شاهد الفقرة التالية) |

## إرسال الطلبات إلى ERP (Outbox)
كل طلب شراء جديد يُحفظ بحالة `erp_sync_status = pending` في نفس الـ transaction. عامل داخل الخادم (`src/services/erpSync/`) يرسل هذه الطلبات إلى ERP واحدًا واحدًا، **فقط** عند `ERP_SYNC_ENABLED=true`.
- **الإعداد:** مدير ERP ينشئ مستخدمًا بدور **Integration** فقط، ثم يُكتب في `.env` على الخادم: `ERP_SYNC_ENABLED=true` و `ERP_API_URL` (https في الإنتاج) و `ERP_API_EMAIL` و `ERP_API_PASSWORD`. لا تُكتب كلمة المرور في Git.
- **مرة واحدة فقط:** ERP يحفظ كل طلب مرة واحدة حسب `public_id`، فإعادة الإرسال بعد انقطاع أو مهلة أو إعادة تشغيل آمنة دائمًا. الطلب يُحجز بـ lease قصير (`erp_locked_until`) فلا يرسله عاملان معًا.
- **الحالات:** `pending` بانتظار الإرسال أو إعادة المحاولة (بعد 30 ث، ثم دقيقة، 2، 4… حتى ساعة كحد أقصى). `synced` استلمه ERP (`erp_reference` = رقم `WEB-…`). `failed` رفضه ERP (400 أو 409) ويحتاج مراجعة يدوية، و`erp_last_error` يشرح السبب بدون بيانات العميل.
- **حساب مرفوض أو ERP متوقف:** تتوقف الدفعة فورًا. وبعد رفض تسجيل الدخول ينتظر العامل (دقيقة، ثم 2، 4… حتى 15 دقيقة) قبل المحاولة التالية، حتى لا يُقفل الحساب.
- **الطلبات القديمة** (قبل هذه الميزة، `erp_sync_status` فارغ) لا تُرسل. نقلها قرار تجاري لاحق.
- **شاشة الإدارة `/admin/erp-sync`:** تعرض حالة كل طلب، وعدد المحاولات، وآخر خطأ مع شرحه بالعربي، ورقم `WEB-…`، وهل الإرسال مفعّل. زر **إعادة الإرسال** للطلب الفاشل (بعد معالجة السبب)، وزر **أرسل الآن** للطلب الذي ينتظر موعد محاولته التالية (`POST /api/admin/erp-sync/:id/retry`). الزرّان يغيّران أعمدة المزامنة فقط، ولا يغيّران حالة الطلب ولا محتواه. ولا يعملان على طلب وصل إلى ERP، أو طلب قديم، أو طلب قيد الإرسال الآن (409).

## الاختبارات
الاختبارات تكتب في قاعدة بيانات، لذلك تعمل **فقط** على قاعدة اختبار مستقلة يحددها `TEST_DATABASE_URL`، ويجب أن ينتهي اسمها بـ `_test` (وإلا ترفض العمل). لا تستعمل `DATABASE_URL` ولا ملف `.env`، ولا تلمس قاعدة الإنتاج.
```powershell
$env:TEST_DATABASE_URL = "postgresql://USER:PASSWORD@localhost:5432/shannana_test"
$env:DATABASE_URL = $env:TEST_DATABASE_URL; npx prisma migrate deploy   # مرة واحدة، وبعد كل migration جديدة
npm test
```

## البنية
```
backend/
├── prisma/schema.prisma      النموذج المعتمد (PHASE 2)
├── prisma.config.ts          إعدادات Prisma 7 + رابط القاعدة
├── scripts/check-db.js       اختبار الاتصال
└── src/
    ├── server.js             نقطة الإقلاع + الإيقاف النظيف
    ├── app.js                إعداد Express (Helmet, CORS, rate limit, static)
    ├── config/               env.js (تحقق Zod) + prisma.js
    ├── routes/ controllers/ services/ validators/
    ├── middleware/           notFound + errorHandler
    ├── utils/                AppError + apiResponse
    └── generated/            (يُولَّد تلقائيًا — لا يُرفع إلى Git)
```
الواجهة الأمامية تُخدَم من المجلد `../frontend` (بجانب backend/) إن وُجد.
