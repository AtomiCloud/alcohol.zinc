import { Section, Row, Column, Text, Link } from '@react-email/components';

interface FooterProps {
  baseUrl: string;
  supportEmail: string;
}

/** Our community channels, the same on every landscape and as argon's site footer. */
const WHATSAPP_URL = 'https://wa.me/message/BXGMZ4HV5M32K1';
const TELEGRAM_URL = 'https://t.me/lazytax';

/** Zero-width spaces stop mail apps turning the address into a map link. */
const ADDRESS = 'LazyTax<br>210&#8203;8 N ST #1577&#8203;2<br>Sacramento, CA&nbsp;9581&#8203;6, USA';

/** Entities, not characters, so the exported HTML stays ASCII. */
const Dot = () => <span dangerouslySetInnerHTML={{ __html: ' &nbsp;&#183;&nbsp; ' }} />;

const FooterLink = ({ href, label }: { href: string; label: string }) => (
  <Link href={href} className="text-ink font-semibold no-underline">
    {label}
  </Link>
);

/** The one footer for every email, below the card: help, community, legal links, address. */
export const Footer = ({ baseUrl, supportEmail }: FooterProps) => (
  <Section>
    <Row>
      <Column align="center" className="px-8 pt-6 pb-2 text-center max-[480px]:px-6">
        <Text className="text-[14px] leading-[1.5] text-muted m-0 mb-2 break-words">
          Need help? <FooterLink href={`mailto:${supportEmail}`} label={supportEmail} />
        </Text>
        <Text className="text-[14px] leading-[1.5] text-muted m-0 mb-2">
          Join us: <FooterLink href={WHATSAPP_URL} label="WhatsApp" />
          <Dot />
          <FooterLink href={TELEGRAM_URL} label="Telegram" />
        </Text>
        <Text className="text-[14px] leading-[1.5] text-muted m-0 mb-4">
          <FooterLink href={`${baseUrl}/legal/privacy`} label="Privacy" />
          <Dot />
          <FooterLink href={`${baseUrl}/legal/terms`} label="Terms" />
          <Dot />
          <FooterLink href={`${baseUrl}/legal/refund`} label="Refunds" />
        </Text>
        <Text className="addr text-[12px] leading-[1.5] text-muted m-0">
          <Link href={baseUrl} className="text-muted no-underline" dangerouslySetInnerHTML={{ __html: ADDRESS }} />
        </Text>
      </Column>
    </Row>
  </Section>
);
