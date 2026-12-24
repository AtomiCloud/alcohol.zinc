import { Section, Text } from '@react-email/components';
import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';

interface VerificationCodeEmailProps {
  code: string;
}

// Logto's SMTP connector substitutes only {{code}}. Brand URLs and support
// must therefore be literal values, unlike Zinc's server-rendered templates.
export const VerificationCodeEmail = ({ code = '{{code}}' }: VerificationCodeEmailProps) => (
  <EmailLayout
    baseUrl="https://lazytax.club"
    supportEmail="support@lazytax.club"
    subject="Your LazyTax verification code"
    previewText="Use this one-time code on the verification screen you opened."
  >
    <Headline>Your verification code</Headline>
    <Lead>Use this code on the LazyTax verification screen you already opened.</Lead>
    <Section className="bg-tint border border-solid border-rim rounded-[14px] mb-4 px-2 py-5">
      <Text className="font-mono font-bold text-[32px] leading-[1.3] tracking-[4px] text-center text-ink m-0">
        {code}
      </Text>
    </Section>
    <Paragraph>Never share this code with anyone. LazyTax support will never ask you for it.</Paragraph>
    <Paragraph>You received this because a verification request used this email address.</Paragraph>
    <Paragraph>If you didn&apos;t request this code, you can ignore this email.</Paragraph>
  </EmailLayout>
);

VerificationCodeEmail.PreviewProps = { code: '482619' } as VerificationCodeEmailProps;

export default VerificationCodeEmail;
