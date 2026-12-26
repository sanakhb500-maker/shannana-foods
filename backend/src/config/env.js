// قراءة متغيرات البيئة والتحقق منها مرة واحدة عند الإقلاع.
// إن كان أي متغير ناقصًا أو خاطئًا يتوقف التطبيق فورًا برسالة واضحة (fail fast).
import 'dotenv/config'
import { z } from 'zod'

const schema = z.object({
  NODE_ENV: z.enum(['development', 'test', 'production']).default('development'),
  PORT: z.coerce.number().int().min(1).max(65535).default(3000),
  DATABASE_URL: z
    .string()
    .min(1, 'مطلوب')
    .refine((v) => /^postgres(ql)?:\/\//.test(v), 'يجب أن يبدأ بـ postgresql://')
    .refine((v) => !v.includes('YOUR_PASSWORD'), 'ما زالت فيه كلمة المرور الوهمية YOUR_PASSWORD — ضع كلمة مرور PostgreSQL الحقيقية'),
  JWT_SECRET: z.string().min(32, 'يجب أن يكون 32 حرفًا على الأقل'),
  WHATSAPP_NUMBER: z.string().regex(/^\d{8,15}$/, 'أرقام فقط (8–15 رقمًا) بدون + أو مسافات'),
  ORDER_WHATSAPP_NUMBER: z.string().regex(/^\d{8,15}$/, 'أرقام فقط (8–15 رقمًا) بدون + أو مسافات'),
  CORS_ORIGINS: z
    .string()
    .default('')
    .transform((v) => v.split(',').map((s) => s.trim()).filter(Boolean)),
  TRUST_PROXY: z.coerce.number().int().min(0).default(0),
  // إرسال الطلبات إلى ERP. مطفأ افتراضيًا: الطلبات تُحفظ بحالة pending ولا يُرسل شيء حتى يُفعَّل صراحةً.
  ERP_SYNC_ENABLED: z
    .enum(['true', 'false', '1', '0', ''], { error: 'true أو false فقط' })
    .default('false')
    .transform((v) => v === 'true' || v === '1'),
  // اتصال ERP (مطلوب فقط عند ERP_SYNC_ENABLED=true). الحساب بدور Integration في ERP، وكلمة المرور لا تُكتب في المستودع.
  ERP_API_URL: z
    .string()
    .default('')
    .refine((v) => v === '' || /^https?:\/\/[^\s]+$/.test(v), 'رابط http(s) مثل https://erp.example.com')
    .transform((v) => v.replace(/\/+$/, '')),
  ERP_API_EMAIL: z.string().default(''),
  ERP_API_PASSWORD: z.string().default(''),
  ERP_SYNC_INTERVAL_MS: z.coerce.number().int().min(1000).max(3_600_000).default(15_000),
  ERP_SYNC_BATCH_SIZE: z.coerce.number().int().min(1).max(100).default(10),
  ERP_REQUEST_TIMEOUT_MS: z.coerce.number().int().min(1000).max(120_000).default(15_000),
}).superRefine((v, ctx) => {
  if (!v.ERP_SYNC_ENABLED) return
  if (!v.ERP_API_URL) ctx.addIssue({ code: 'custom', path: ['ERP_API_URL'], message: 'مطلوب عند ERP_SYNC_ENABLED=true' })
  if (!v.ERP_API_EMAIL) ctx.addIssue({ code: 'custom', path: ['ERP_API_EMAIL'], message: 'مطلوب عند ERP_SYNC_ENABLED=true' })
  if (!v.ERP_API_PASSWORD) ctx.addIssue({ code: 'custom', path: ['ERP_API_PASSWORD'], message: 'مطلوب عند ERP_SYNC_ENABLED=true' })
  if (v.NODE_ENV === 'production' && v.ERP_API_URL.startsWith('http://') && !/^http:\/\/(localhost|127\.0\.0\.1)([:/]|$)/.test(v.ERP_API_URL)) {
    ctx.addIssue({ code: 'custom', path: ['ERP_API_URL'], message: 'في الإنتاج يجب أن يكون https (كلمة مرور الحساب تمر عبره)' })
  }
})

const parsed = schema.safeParse(process.env)

if (!parsed.success) {
  console.error('\n❌ إعدادات البيئة (.env) غير صحيحة:\n')
  for (const issue of parsed.error.issues) {
    console.error(`  • ${issue.path.join('.')}: ${issue.message}`)
  }
  console.error('\nراجع الملف backend/.env (القالب: backend/.env.example)\n')
  process.exit(1)
}

export const env = Object.freeze(parsed.data)
